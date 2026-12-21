using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Milieu.Assets;
using Milieu.Backdrop;
using Milieu.Imaging;
using Milieu.Lighting;

namespace Milieu.Gui;

/// <summary>
/// The one window: a preview grid at the top (click to apply), "Add more…", the Sky/Room choice, and a Settings panel
/// that starts collapsed. All decisions come from the pure view models; ImGui draws off the framework thread, so every
/// action is posted to the controller and runs at the start of the next framework tick.
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private readonly BackdropController controller;
    private readonly Configuration config;
    private readonly Action save;
    private readonly SceneGridViewModel grid;
    private readonly ThumbnailCache thumbs;
    private readonly Func<bool> syncedAvailable;
    private readonly Func<LightingStatusSnapshot> lightingStatus;
    private readonly bool lightingAvailable;
    private readonly Func<NightStatus> nightStatus;
    private readonly bool nightAvailable;
    private readonly Func<bool> localLightsActive;
    private readonly Func<SunOffStatus> sunOffStatus;
    private readonly bool sunOffAvailable;
    private readonly FileDialogManager files = new();

    private static readonly Vector4 Red = new(1f, 0.4f, 0.4f, 1f);
    private static readonly Vector4 Yellow = new(1f, 0.85f, 0.3f, 1f);
    private static readonly Vector2 TileSize = new(176, 88);

    public MainWindow(BackdropController controller, Configuration config, Action save, SceneGridViewModel grid, ThumbnailCache thumbs,
                      Func<bool> localLightsActive, Func<bool>? syncedAvailable = null, Func<LightingStatusSnapshot>? lightingStatus = null, bool lightingAvailable = false,
                      Func<NightStatus>? nightStatus = null, bool nightAvailable = false,
                      Func<SunOffStatus>? sunOffStatus = null, bool sunOffAvailable = false)
        : base($"Milieu (build {Plugin.BuildNumber})###MilieuMain")
    {
        this.localLightsActive = localLightsActive;
        this.sunOffStatus = sunOffStatus ?? (() => SunOffStatus.Off);
        this.sunOffAvailable = sunOffAvailable;
        this.nightStatus = nightStatus ?? (() => NightStatus.Off);
        this.nightAvailable = nightAvailable;
        this.syncedAvailable = syncedAvailable ?? (() => false);
        this.lightingStatus = lightingStatus ?? (() => LightingStatusSnapshot.Initial);
        this.lightingAvailable = lightingAvailable;
        this.controller = controller;
        this.config = config;
        this.save = save;
        this.grid = grid;
        this.thumbs = thumbs;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 360), MaximumSize = new Vector2(2400, 2400) };
    }

    /// <summary>Dalamud's config button: open with the Settings panel expanded.</summary>
    public void OpenSettings()
    {
        IsOpen = true;
        grid.RequestSettingsExpanded();
    }

    public override void Draw()
    {
        var vm = new BackdropViewModel(controller.Status, controller.UiBlocker, config, syncedAvailable());
        grid.OnDraw();
        DrawStatus(vm);
        DrawGrid();
        DrawModes(vm);
        DrawSettings(vm);
        files.Draw();
    }

    private static void DrawStatus(BackdropViewModel vm)
    {
        if (vm.StatusText.Length > 0 && !vm.IsConverting)
            ImGui.TextColored(vm.StatusSeverity == Severity.Error ? Red : vm.StatusSeverity == Severity.Warning ? Yellow : Vector4.One, vm.StatusText);
        foreach (var w in vm.WarningTexts) ImGui.TextColored(Yellow, w);
    }

    private void DrawGrid()
    {
        ImGui.TextDisabled(SceneGridViewModel.Header);
        var size = TileSize * ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var pad = ImGui.GetStyle().FramePadding * 2;
        var perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (size.X + pad.X + spacing)));
        var tiles = grid.Tiles;
        thumbs.Retain(config.UserImages.ToArray());
        for (var i = 0; i < tiles.Count; i++)
        {
            if (i % perRow != 0) ImGui.SameLine();
            DrawTile(tiles[i], size);
        }
        if (ImGui.Button("Add more…"))
            files.OpenFileDialog("Choose a panorama", ImageLoader.FileDialogFilter, (ok, path) => { if (ok) grid.AddMore(path); });
        if (grid.ShowDownloadAll)
        {
            ImGui.SameLine();
            if (ImGui.Button("Download all")) grid.DownloadAll();
        }
        ImGui.Spacing();
    }

    private void DrawTile(Tile tile, Vector2 size)
    {
        using var id = ImRaii.PushId(tile.Id);
        using var group = ImRaii.Group();
        var start = ImGui.GetCursorScreenPos();
        var end = start + size + ImGui.GetStyle().FramePadding * 2;

        // The remove hit area is submitted BEFORE the tile button: ImGui gives the hover (and so
        // the click) to the first item submitted under the mouse, so a button submitted after the
        // tile, on top of it, could never be clicked. Its glyph is drawn after, so it shows on top.
        var removeClicked = false;
        var removeHovered = false;
        var removeSide = ImGui.GetTextLineHeight() + 4 * ImGuiHelpers.GlobalScale;
        var removeMin = new Vector2(end.X - removeSide - 3 * ImGuiHelpers.GlobalScale, start.Y + 3 * ImGuiHelpers.GlobalScale);
        if (tile.CanRemove)
        {
            ImGui.SetCursorScreenPos(removeMin);
            removeClicked = ImGui.InvisibleButton("remove", new Vector2(removeSide, removeSide));
            removeHovered = ImGui.IsItemHovered();
            if (removeHovered) ImGui.SetTooltip("Remove from the list");
            ImGui.SetCursorScreenPos(start);
        }

        var wrap = thumbs.Get(tile);
        bool clicked;
        if (wrap != null) clicked = ImGui.ImageButton(wrap.Handle, size, Vector2.Zero, Vector2.One);
        else clicked = ImGui.Button(tile.Kind == TileKind.None ? "None" : tile.Label, size + ImGui.GetStyle().FramePadding * 2);
        if (clicked) grid.Click(tile);
        if (ImGui.IsItemHovered() && !removeHovered && tile.Kind == TileKind.User) ImGui.SetTooltip(tile.Id);

        var draw = ImGui.GetWindowDrawList();
        if (tile.Selected) draw.AddRect(start, end, ImGui.GetColorU32(new Vector4(1f, 0.75f, 0.2f, 1f)), 4, ImDrawFlags.None, 3 * ImGuiHelpers.GlobalScale);
        if (tile.Overlay.Length > 0)
        {
            var textSize = ImGui.CalcTextSize(tile.Overlay);
            var at = new Vector2(start.X + (end.X - start.X - textSize.X) / 2, end.Y - textSize.Y - 6);
            draw.AddRectFilled(at - new Vector2(4, 2), at + textSize + new Vector2(4, 2), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.65f)), 3);
            draw.AddText(at, ImGui.GetColorU32(Vector4.One), tile.Overlay);
        }
        if (tile.CanRemove)
        {
            var removeMax = removeMin + new Vector2(removeSide, removeSide);
            var bg = ImGui.GetStyle().Colors[(int)(removeHovered ? ImGuiCol.ButtonHovered : ImGuiCol.Button)];
            draw.AddRectFilled(removeMin, removeMax, ImGui.GetColorU32(bg with { W = 0.9f }), 3);
            var glyph = ImGui.CalcTextSize("×");
            draw.AddText(removeMin + (new Vector2(removeSide, removeSide) - glyph) / 2, ImGui.GetColorU32(Vector4.One), "×");
            if (removeClicked) grid.Remove(tile);
        }
        ImGui.TextUnformatted(tile.Kind == TileKind.None ? "None" : tile.Label);
    }

    private void DrawModes(BackdropViewModel vm)
    {
        var mode = (int)config.Mode;
        var changed = ImGui.RadioButton("Sky dome", ref mode, (int)DomeMode.Sky);
        ImGui.SameLine();
        changed |= ImGui.RadioButton("Room dome", ref mode, (int)DomeMode.Room);
        if (changed)
        {
            config.Mode = (DomeMode)mode;
            save();
            controller.Post(controller.ApplyRebuild);   // one swap at the new mode's settings and placement
        }
        if (vm.ShowRoomHint) ImGui.TextColored(Yellow, BackdropViewModel.RoomHint);
        DrawDelivery(vm);
    }

    /// <summary>"Visible to": hidden only when the kill switch (Plugin.SyncedAvailable) is off.</summary>
    private void DrawDelivery(BackdropViewModel vm)
    {
        if (!vm.SyncedAvailable) return;
        ImGui.TextUnformatted("Visible to:");
        var current = (int)config.Delivery;
        var changed = false;
        var labels = vm.DeliveryLabels;
        for (var i = 0; i < labels.Count; i++)
        {
            changed |= ImGui.RadioButton(labels[i], ref current, i);
            if (BackdropViewModel.DeliveryTooltip((Sync.DeliveryMode)i) is { } tip && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
        if (changed) controller.Post(BackdropViewModel.DeliveryChange(config, (Sync.DeliveryMode)current, save, controller.ApplyDelivery));
        if (vm.DeliveryHint.Length > 0) ImGui.TextDisabled(vm.DeliveryHint);
    }

    private void DrawSettings(BackdropViewModel vm)
    {
        if (grid.ConsumeSettingsExpand()) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        if (!ImGui.CollapsingHeader("Settings")) return;
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(vm.SettingsScopeNote);
        ImGui.PopTextWrapPos();

        var d = config.Current;
        var (rMin, rMax) = DomeSettings.RadiusRange(config.Mode);
        var (_, hMax) = DomeSettings.HeightRange(config.Mode);
        var hMin = d.HeightMin(config.Mode, controller.HalfDomeAvailable);
        Slider("Radius", "Radius", d.Radius, rMin, rMax, v => d.Radius = v, "%.1f");
        Slider("Vertical scale", "VerticalScale", d.VerticalScale, DomeSettings.VerticalScaleRange.Min, DomeSettings.VerticalScaleRange.Max, v => d.VerticalScale = v);
        Slider(d.GroundProjection ? "Camera height" : "Height", "Height", d.HeightOffset, hMin, hMax, v => d.HeightOffset = v);
        if (d.GroundProjection && ImGui.IsItemHovered())
            ImGui.SetTooltip(DomeSettings.HeightTooltip(controller.HalfDomeAvailable));
        Slider("Yaw", "Yaw", d.YawDegrees, DomeSettings.YawRange.Min, DomeSettings.YawRange.Max, v => d.YawDegrees = v, "%.0f°");
        var projection = d.GroundProjection;
        if (ImGui.Checkbox("Ground projection", ref projection))
        {
            BackdropViewModel.ProjectionToggle(d, config.Mode, projection);
            save();
            controller.Post(controller.ApplyRebuild);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(DomeSettings.ProjectionTooltip(controller.HalfDomeAvailable));
        if (d.ShowsBottomChoice(controller.HalfDomeAvailable))
        {
            ImGui.TextUnformatted(DomeSettings.BottomLabel);
            var bottom = (int)d.Bottom;
            var bottomChanged = false;
            for (var i = 0; i < DomeSettings.BottomLabels.Length; i++)
            {
                ImGui.SameLine();
                bottomChanged |= ImGui.RadioButton(DomeSettings.BottomLabels[i], ref bottom, i);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(DomeSettings.BottomTooltip((GameFiles.DomeBottom)i));
            }
            if (bottomChanged)
            {
                d.Bottom = (GameFiles.DomeBottom)bottom;
                save();
                controller.Post(controller.ApplyRebuild);
            }
        }
        var status = d.ProjectionStatus(controller.HalfDomeAvailable);
        if (d.IsProjectionInactive(controller.HalfDomeAvailable)) ImGui.TextColored(Yellow, status);
        else ImGui.TextDisabled(status);

        ImGui.Separator();
        Slider("Horizontal repeat", "HorizontalRepeat", config.HorizontalRepeat, Configuration.RepeatRange.Min, Configuration.RepeatRange.Max, v => config.HorizontalRepeat = BackdropViewModel.SnapRepeat(v));
        Slider("Vertical repeat", "VerticalRepeat", config.VerticalRepeat, Configuration.RepeatRange.Min, Configuration.RepeatRange.Max, v => config.VerticalRepeat = BackdropViewModel.SnapRepeat(v));
        var flip = config.FlipHorizontal;
        if (ImGui.Checkbox("Flip horizontally", ref flip))
        {
            config.FlipHorizontal = flip;
            save();
            controller.Post(controller.ApplyRebuild);
        }
        Slider("Brightness", "Brightness", config.Brightness, Configuration.BrightnessRange.Min, Configuration.BrightnessRange.Max, v => config.Brightness = v);

        ImGui.Separator();
        if (vm.IsBundledSelection) ImGui.TextDisabled(Messages.Template(MessageKey.BundledNote));
        using (ImRaii.Disabled(!vm.HdrControlsEnabled))
        {
            var ev = config.ExposureEv;
            if (ImGui.SliderFloat("Exposure (EV)", ref ev, Configuration.ExposureRange.Min, Configuration.ExposureRange.Max, "%.1f")) config.ExposureEv = ev;
            if (ImGui.IsItemDeactivatedAfterEdit()) { save(); controller.Post(controller.RequestReconvert); }
            var op = (int)config.ToneMap;
            if (ImGui.Combo("Tone map", ref op, "None\0Reinhard\0ACES\0"))
            {
                config.ToneMap = (ToneMapOperator)op;
                save();
                controller.Post(controller.RequestReconvert);
            }
        }
        using (ImRaii.Disabled(vm.IsBundledSelection))
        {
            var size = config.MaxTextureWidth == 4096 ? 1 : 0;
            if (ImGui.Combo("Texture size", ref size, "8192 x 4096\04096 x 2048\0"))
            {
                config.MaxTextureWidth = size == 1 ? 4096 : 8192;
                save();
                controller.Post(controller.RequestReconvert);
            }
        }

        ImGui.Separator();
        using (ImRaii.Disabled(!vm.CanRecenter)) if (ImGui.Button("Re-centre on me")) controller.Post(controller.Recenter);
        if (vm.RecenterTooltip is { } recenterTip && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(recenterTip);
        if (grid.ShowCreditsLink)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Credits")) Dalamud.Utility.Util.OpenLink(BackdropPins.CreditsUrl);
        }
        DrawLighting(vm);
        DrawSunOff();
        DrawNight();
    }

    /// <summary>"Game sun" (docs/adr/0013), only when the kill switch (Plugin.SunOffAvailable) is on.</summary>
    private void DrawSunOff()
    {
        var vm = new SunOffViewModel(sunOffStatus(), sunOffAvailable, lightingAvailable && localLightsActive());
        if (!vm.Visible) return;
        ImGui.Separator();
        ImGui.TextUnformatted(SunOffViewModel.Header);
        var on = config.SunOffWhileShown;
        using (ImRaii.Disabled(!vm.ControlsEnabled))
            if (ImGui.Checkbox(SunOffViewModel.ToggleLabel, ref on)) controller.Post(SunOffViewModel.Change(config, on, save));
        if (vm.StatusText.Length > 0)
            ImGui.TextColored(vm.StatusSeverity == Severity.Error ? Red : vm.StatusSeverity == Severity.Warning ? Yellow : Vector4.One, vm.StatusText);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled(vm.NoteText);
        ImGui.PopTextWrapPos();
    }

    /// <summary>"Time of day" (docs/adr/0012), only when the kill switch (Plugin.NightAvailable) is on.</summary>
    private void DrawNight()
    {
        var vm = new NightViewModel(nightStatus(), nightAvailable);
        if (!vm.Visible) return;
        ImGui.Separator();
        ImGui.TextUnformatted(NightViewModel.Header);
        var on = config.NightWhileShown;
        if (ImGui.Checkbox(NightViewModel.ToggleLabel, ref on)) controller.Post(NightViewModel.Change(config, on, save));
        if (vm.StatusText.Length > 0)
            ImGui.TextColored(vm.StatusSeverity == Severity.Error ? Red : vm.StatusSeverity == Severity.Warning ? Yellow : Vector4.One, vm.StatusText);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled(NightViewModel.Note);
        ImGui.PopTextWrapPos();
    }

    /// <summary>
    /// "Scene lighting" (docs/adr/0009), only when the kill switch (Plugin.LightingAvailable) is on. The window writes the
    /// config and saves; SceneLighting reads it on its next framework tick.
    /// </summary>
    private void DrawLighting(BackdropViewModel backdrop)
    {
        var vm = new LightingViewModel(lightingStatus(), config, lightingAvailable, backdrop.EffectiveDelivery, localLightsActive());
        if (!vm.Visible) return;
        ImGui.Separator();
        ImGui.TextUnformatted(LightingViewModel.Header);
        using (ImRaii.Disabled(!vm.ControlsEnabled))
        {
            // Every lighting control goes through LightChange: set + save + a synced light rebuild request (docs/adr/0011).
            var on = config.SceneLighting;
            if (ImGui.Checkbox(LightingViewModel.ToggleLabel, ref on))
                controller.Post(LightingViewModel.LightChange(config, c => c.SceneLighting = on, save, controller.RequestLightRebuild));
            var strength = config.LightStrength;
            if (ImGui.SliderFloat(LightingViewModel.StrengthLabel, ref strength, Configuration.LightStrengthRange.Min, Configuration.LightStrengthRange.Max, "%.2f"))
                config.LightStrength = Math.Clamp(strength, Configuration.LightStrengthRange.Min, Configuration.LightStrengthRange.Max);
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                var s = config.LightStrength;
                controller.Post(LightingViewModel.LightChange(config, c => c.LightStrength = s, save, controller.RequestLightRebuild));
            }
            var fills = config.FillLightCount;
            if (ImGui.SliderInt(LightingViewModel.FillsLabel, ref fills, Configuration.FillLightRange.Min, Configuration.FillLightRange.Max))
                config.FillLightCount = Math.Clamp(fills, Configuration.FillLightRange.Min, Configuration.FillLightRange.Max);
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                var f = config.FillLightCount;
                controller.Post(LightingViewModel.LightChange(config, c => c.FillLightCount = f, save, controller.RequestLightRebuild));
            }
        }
        if (vm.StatusText.Length > 0)
            ImGui.TextColored(vm.StatusSeverity == Severity.Error ? Red : vm.StatusSeverity == Severity.Warning ? Yellow : Vector4.One, vm.StatusText);
        ImGui.PushTextWrapPos(0f);   // the estimated note is long: wrap at the window edge
        foreach (var note in vm.Notes) ImGui.TextDisabled(note);
        ImGui.PopTextWrapPos();
    }

    /// <summary>Every slider applies once, on release (single-swap rule: placement, height or rebuild).</summary>
    private void Slider(string label, string key, float value, float min, float max, Action<float> set, string format = "%.2f")
    {
        var v = value;
        if (ImGui.SliderFloat(label, ref v, min, max, format)) set(Math.Clamp(v, min, max));
        if (!ImGui.IsItemDeactivatedAfterEdit()) return;
        save();
        controller.Post(BackdropViewModel.ApplyOf(key) switch
        {
            SliderApply.Placement => controller.ApplyPlacement,
            SliderApply.Height => controller.ApplyHeight,
            _ => controller.ApplyRebuild,
        });
    }

    public void Dispose() => thumbs.Dispose();
}
