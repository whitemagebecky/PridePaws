using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace PridePaws.Windows;

/// <summary>
/// The settings window. Changes apply to the live configuration immediately
/// Can edit the following: paw print duration it is shown, 
/// interval at which it is drawn,
/// minimap pawprint scale,
/// map pawprint scale,
/// paws on minimap,
/// paws on map,
/// the type of animal(puppy, kitty, and rabbit),
/// the color palette(too many to list)
/// </summary>
public class ConfigWindow : Window, IDisposable
{
    private readonly Configuration configuration;

    //Window config
    public ConfigWindow(Plugin plugin)
        : base("PridePaws Settings")
    {
        Flags = ImGuiWindowFlags.NoCollapse;

        Size = new Vector2(400, 450);
        SizeCondition = ImGuiCond.FirstUseEver;

        configuration = plugin.Configuration;
    }

    public void Dispose() { }

    public override void Draw()
    {
        ImGui.Text("Paw Print Settings");

        //Sliders
        DrawFloatSlider("Minimap Scale", configuration.MinimapScale,
            Configuration.MinMinimapScale, Configuration.MaxMinimapScale, "%.2f",
            value => configuration.MinimapScale = value);

        DrawFloatSlider("Map Scale", configuration.MapScale,
            Configuration.MinMapScale, Configuration.MaxMapScale, "%.2f",
            value => configuration.MapScale = value);

        DrawFloatSlider("Duration", configuration.Duration,
            Configuration.MinDuration, Configuration.MaxDuration, "%.1f sec",
            value => configuration.Duration = value);

        DrawFloatSlider("Interval", configuration.Interval,
            Configuration.MinInterval, Configuration.MaxInterval, "%.2f sec",
            value => configuration.Interval = value);

        //Drop downs for print and palette selections
        DrawCombo("Animal", configuration.SelectedAnimal, PawPrintDesign.PawPrintPaths.Keys,
            value => configuration.SelectedAnimal = value);

        DrawCombo("Palette", configuration.SelectedPalette, PawPrintDesign.PrideColors.Keys,
            value => configuration.SelectedPalette = value);

        ImGui.Separator();
        ImGui.Spacing();

        //Checkboxes
        DrawCheckbox("Show Minimap Paw Prints", configuration.MinimapEnabled,
            value => configuration.MinimapEnabled = value);

        DrawCheckbox("Show Map Paw Prints", configuration.MapEnabled,
            value => configuration.MapEnabled = value);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.Button("Restore Defaults"))
        {
            configuration.ResetToDefaults();
            configuration.Save();
        }
    }

    /// <summary>
    /// A float slider. The new value is applied to the configuration while
    /// dragging, but saved to disk only once, when the user lets go.
    /// </summary>
    private void DrawFloatSlider(string label, float current, float min, float max, string format, Action<float> apply)
    {
        float value = current;

        if (ImGui.SliderFloat(label, ref value, min, max, format))
        {
            apply(value);
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            configuration.Save();
        }
    }

    /// <summary>A drop-down list of strings; saves as soon as an entry is picked.</summary>
    private void DrawCombo(string label, string current, IEnumerable<string> options, Action<string> apply)
    {
        if (!ImGui.BeginCombo(label, current))
        {
            return;
        }

        foreach (string option in options)
        {
            bool isSelected = option == current;

            if (ImGui.Selectable(option, isSelected))
            {
                apply(option);
                configuration.Save();
            }

            if (isSelected)
            {
                ImGui.SetItemDefaultFocus();
            }
        }

        ImGui.EndCombo();
    }

    /// <summary>A checkbox; saves as soon as it is toggled.</summary>
    private void DrawCheckbox(string label, bool current, Action<bool> apply)
    {
        bool value = current;

        if (ImGui.Checkbox(label, ref value))
        {
            apply(value);
            configuration.Save();
        }
    }
}
