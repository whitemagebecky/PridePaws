using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using Dalamud.Plugin;
using PridePaws.Windows;
using System;

namespace PridePaws;

// Plugin entry point. Dalamud constructs this class on load
// and calls Dispose when the plugin unloads.
// All registered handlers and listeners must be removed during disposal.
public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;

    private const string CommandName = "/pridepaws";

    // Addon names used when registering lifecycle listeners. Will check if the AreaMap(map) or NaviMap(minimap) is showing/loaded
    private const string AreaMapAddonName = PawPrintRenderer.AreaMapAddonName;
    private const string NaviMapAddonName = PawPrintRenderer.NaviMapAddonName;

    private readonly PawPrintTracker pawPrintTracker = new();
    private readonly PawPrintRenderer renderer;

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("PridePaws");

    private ConfigWindow ConfigWindow { get; init; }

    public Plugin()
    {
        // Load saved settings, or start with defaults on first run
        Configuration = PluginInterface.GetPluginConfig() as Configuration
            ?? new Configuration();

        renderer = new PawPrintRenderer(Configuration, pawPrintTracker);
        ConfigWindow = new ConfigWindow(this);

        WindowSystem.AddWindow(ConfigWindow);

        // Chat command: /pridepaws opens the settings window.
        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open PridePaws settings"
        });

        // Draw plugin windows (ImGui) every frame.
        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;

        // Update the trail logic every framework tick.
        Framework.Update += UpdatePawPrints;

        // Checks for zone change
        ClientState.TerritoryChanged += OnTerritoryChanged;

        // Let Dalamud's plugin installer open the settings window.
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleConfigUi;

        // Full AreaMap(map) lifecycle.
        AddonLifecycle.RegisterListener(AddonEvent.PostSetup, AreaMapAddonName, renderer.OnMapSetup);
        AddonLifecycle.RegisterListener(AddonEvent.PreUpdate, AreaMapAddonName, renderer.OnMapUpdate);
        AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, AreaMapAddonName, renderer.OnMapFinalize);

        // _NaviMap(Minimap) lifecycle. 
        AddonLifecycle.RegisterListener(AddonEvent.PreDraw, NaviMapAddonName, renderer.OnMinimapDraw);
        AddonLifecycle.RegisterListener(AddonEvent.PreHide, NaviMapAddonName, renderer.OnMinimapRelease);
        AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, NaviMapAddonName, renderer.OnMinimapRelease);

        Log.Information("PridePaws loaded.");
    }

    public void Dispose()
    {
        try
        {
            // Step 1: Unsubscribe from managed events and remove the chat command.
            Framework.Update -= UpdatePawPrints;
            ClientState.TerritoryChanged -= OnTerritoryChanged;
            PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
            PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
            PluginInterface.UiBuilder.OpenMainUi -= ToggleConfigUi;
            CommandManager.RemoveHandler(CommandName);

            // Step 2: Perform native UI cleanup on the framework thread.
            // Wait for cleanup to complete before continuing with disposal.
            try
            {
                Framework.RunOnFrameworkThread(() =>
                {
                    try
                    {
                        // Listeners go first and independently, so a failure while freeing nodes can never leave a listener registered to a dead plugin.
                        AddonLifecycle.UnregisterListener(renderer.OnMapSetup);
                        AddonLifecycle.UnregisterListener(renderer.OnMapUpdate);
                        AddonLifecycle.UnregisterListener(renderer.OnMapFinalize);
                        AddonLifecycle.UnregisterListener(renderer.OnMinimapDraw);
                        AddonLifecycle.UnregisterListener(renderer.OnMinimapRelease);
                    }
                    finally
                    {
                        renderer.Clear();
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "PridePaws: native cleanup failed during Dispose.");
            }
        }
        finally
        {
            // Step 3: Clear managed state and dispose of the settings window.
            pawPrintTracker.Clear();
            WindowSystem.RemoveAllWindows();
            ConfigWindow.Dispose();
        }
    }

    // Clears all prints when the player changes zone
    private void OnTerritoryChanged(uint territoryId)
    {
        // Schedule cleanup on the framework thread because the renderer
        // accesses native game UI memory.
        _ = Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                ClearAll();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "PridePaws: failed to clear paw prints on territory change.");
            }
        });
    }

    // Updates the tracker with the player's state every framework tick.
    private void UpdatePawPrints(IFramework framework)
    {
        var player = ObjectTable.LocalPlayer;

        // Clear the trail when no local player is available.
        if (player == null)
        {
            ClearAll();
            return;
        }

        // Restrict duration and interval to their supported configuration ranges.
        pawPrintTracker.Duration = Math.Clamp(Configuration.Duration, Configuration.MinDuration, Configuration.MaxDuration);
        pawPrintTracker.Interval = Math.Clamp(Configuration.Interval, Configuration.MinInterval, Configuration.MaxInterval);

        pawPrintTracker.Update(player.Position, player.Rotation);
    }

    // Clears rendered nodes before resetting the managed tracker.
    private void ClearAll()
    {
        renderer.Clear();
        pawPrintTracker.Clear();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            default:
                {
                    ToggleConfigUi();
                    break;
                }
        }
    }

    public void ToggleConfigUi()
    {
        ConfigWindow.Toggle();
    }
}
