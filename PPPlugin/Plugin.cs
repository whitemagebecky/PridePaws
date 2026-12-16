using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using Dalamud.Plugin;
using PridePaws.Windows;
using System;

namespace PridePaws;

/// <summary>
/// Plugin entry point. Dalamud constructs this class when the plugin loads
/// and calls <see cref="Dispose"/> when it unloads.
///
/// Rule of thumb for this file: everything subscribed to in the constructor
/// must be unsubscribed in Dispose. A handler left registered after unload
/// points at code that no longer exists, which crashes the game.
/// </summary>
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
            // Step 1: stop every source of new work, so nothing can call into
            // us while we tear down.
            Framework.Update -= UpdatePawPrints;
            ClientState.TerritoryChanged -= OnTerritoryChanged;
            PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
            PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
            PluginInterface.UiBuilder.OpenMainUi -= ToggleConfigUi;
            CommandManager.RemoveHandler(CommandName);

            // Step 2: native cleanup. Touching game UI memory is only safe on
            // the framework thread, so run it there and WAIT for it to finish.
            // Unloading before it completes would leave our nodes attached to
            // the game's UI. A failure is logged and does not stop the rest of
            // the shutdown.
            try
            {
                Framework.RunOnFrameworkThread(() =>
                {
                    try
                    {
                        // Listeners go first and independently, so a failure
                        // while freeing nodes can never leave a listener
                        // registered to a dead plugin.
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
            // Step 3: managed cleanup always runs.
            pawPrintTracker.Clear();
            WindowSystem.RemoveAllWindows();
            ConfigWindow.Dispose();
        }
    }

    /// <summary>Clears all prints when the player changes zone.</summary>
    private void OnTerritoryChanged(uint territoryId)
    {
        // The renderer frees native nodes, so this must run on the framework
        // thread. RunOnFrameworkThread runs the action right away if we are
        // already on it. (TODO(verify): which thread raises TerritoryChanged
        // in your Dalamud API version.)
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

    /// <summary>Runs every framework tick: feeds the player's state to the tracker.</summary>
    private void UpdatePawPrints(IFramework framework)
    {
        var player = ObjectTable.LocalPlayer;

        // No local player (login screen, loading screen, between zones):
        // remove everything. Both Clear() calls return immediately when there
        // is nothing to clear, so doing this every frame is cheap.
        if (player == null)
        {
            ClearAll();
            return;
        }

        // Clamp the user's values to the supported ranges. The tracker never
        // sees a duration or interval that could divide by zero or run away.
        pawPrintTracker.Duration = Math.Clamp(Configuration.Duration, Configuration.MinDuration, Configuration.MaxDuration);
        pawPrintTracker.Interval = Math.Clamp(Configuration.Interval, Configuration.MinInterval, Configuration.MaxInterval);

        pawPrintTracker.Update(player.Position, player.Rotation);
    }

    /// <summary>Removes every native node and forgets every tracked print.</summary>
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
