using Dalamud.Configuration;
using System;

namespace PridePaws;

/// <summary>
/// User settings, serialized to JSON by Dalamud (Newtonsoft.Json) whenever
/// <see cref="Save"/> is called. Only public instance properties are saved;
/// constants are static, so the serializer ignores them.
/// </summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    // ------------------------------------------------------------------
    // Valid ranges. The plugin code and the config window share these, so
    // the sliders and the clamps in Plugin/Renderer can never disagree.
    // ------------------------------------------------------------------
    public const float MinDuration = 30f;
    public const float MaxDuration = 60f;
    public const float MinInterval = 1f;
    public const float MaxInterval = 5f;
    public const float MinMinimapScale = 1f;
    public const float MaxMinimapScale = 2f;
    public const float MinMapScale = 1f;
    public const float MaxMapScale = 2f;

    // ------------------------------------------------------------------
    // Defaults. Defined once and used by BOTH the property initializers
    // below and ResetToDefaults(), so "Restore Defaults" always matches
    // what a brand-new install gets.
    // ------------------------------------------------------------------
    public const float DefaultMinimapScale = 1.25f;
    public const float DefaultMapScale = 1.25f;
    public const float DefaultDuration = 30f;
    public const float DefaultInterval = 2.25f;

    // Required by IPluginConfiguration. Bump it if the saved format changes
    // in a way that needs migration code.
    public int Version { get; set; } = 0;

    // Visual size multipliers for the minimap and the full map.
    public float MinimapScale { get; set; } = DefaultMinimapScale;
    public float MapScale { get; set; } = DefaultMapScale;

    // How long a paw print stays visible, in seconds.
    public float Duration { get; set; } = DefaultDuration;

    // Seconds between paw prints.
    public float Interval { get; set; } = DefaultInterval;

    // Keys into PawPrintDesign.PawPrintPaths and PawPrintDesign.PrideColors.
    // PawPrintDesign falls back to a default if a saved key no longer exists.
    public string SelectedAnimal { get; set; } = PawPrintDesign.DefaultAnimal;
    public string SelectedPalette { get; set; } = PawPrintDesign.DefaultPalette;

    // Renamed from mapEnabled / minimapEnabled to match the PascalCase used by
    // every other property. Newtonsoft.Json falls back to a case-insensitive
    // name match on load, so existing saved values should still be read. Both
    // default to true anyway, so the worst case is the default.
    public bool MapEnabled { get; set; } = true;
    public bool MinimapEnabled { get; set; } = true;

    // Note: IsConfigWindowMovable and SomePropertyToBeSavedAndWithADefault
    // (sample-template leftovers nothing used) were removed. Saved files that
    // still contain them are fine; unknown JSON members are ignored on load.

    /// <summary>Puts every setting back to its default. Call <see cref="Save"/> afterwards.</summary>
    public void ResetToDefaults()
    {
        MinimapScale = DefaultMinimapScale;
        MapScale = DefaultMapScale;
        Duration = DefaultDuration;
        Interval = DefaultInterval;
        SelectedAnimal = PawPrintDesign.DefaultAnimal;
        SelectedPalette = PawPrintDesign.DefaultPalette;
        MapEnabled = true;
        MinimapEnabled = true;
    }

    /// <summary>Writes the current settings to disk.</summary>
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
