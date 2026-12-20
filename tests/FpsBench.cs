using Godot;
using System;
using System.Diagnostics;

namespace GodotGvrm.Tests;

/// <summary>
/// Measures the demo's steady frame rate: warm-up, then an averaging window.
/// Options: --bench-warmup=10 --bench-seconds=10 --bench-nosort --bench-noskin --bench-novsync --bench-label=text
/// </summary>
public partial class FpsBench : Node
{
    public override async void _Ready()
    {
        double warm = 10, secs = 10;
        bool nosort = false, noskin = false, novsync = false;
        string label = "";
        foreach (var a in OS.GetCmdlineUserArgs())
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (a.StartsWith("--bench-warmup=")) double.TryParse(a.Substring(15), System.Globalization.NumberStyles.Float, ci, out warm);
            else if (a.StartsWith("--bench-seconds=")) double.TryParse(a.Substring(16), System.Globalization.NumberStyles.Float, ci, out secs);
            else if (a == "--bench-nosort") nosort = true;
            else if (a == "--bench-noskin") noskin = true;
            else if (a == "--bench-novsync") novsync = true;
            else if (a.StartsWith("--bench-label=")) label = a.Substring(14);
        }
        if (novsync) DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;

        var demo = GD.Load<PackedScene>("res://demo/demo.tscn").Instantiate();
        AddChild(demo);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        var avatar = demo.GetNodeOrNull<GvrmAvatar>("Avatar");
        if (avatar != null)
        {
            if (nosort) avatar.UseSorting = false;
            if (noskin) avatar.SkinEnabled = false;
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < warm)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        int frames = 0;
        double worst = 0, best = double.MaxValue;
        double t0 = sw.Elapsed.TotalSeconds, last = t0;
        while (sw.Elapsed.TotalSeconds - t0 < secs)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            double now = sw.Elapsed.TotalSeconds;
            double dt = now - last;
            last = now;
            frames++;
            if (dt > worst) worst = dt;
            if (dt < best) best = dt;
        }
        double elapsed = sw.Elapsed.TotalSeconds - t0;
        var vs = GetViewport().GetVisibleRect().Size;
        GD.Print($"FPS_BENCH label={label} renderer={RenderingServer.GetCurrentRenderingMethod()} build={(OS.IsDebugBuild() ? "debug" : "release")} vsync={DisplayServer.WindowGetVsyncMode()} " +
                 $"window={(int)vs.X}x{(int)vs.Y} sort={!nosort} skin={!noskin} warmup={warm:F1}s window_s={elapsed:F2}s frames={frames} avg_fps={frames / elapsed:F1} " +
                 $"slowest_frame_ms={worst * 1000:F1} fastest_frame_ms={best * 1000:F1} playing={avatar?.Playing} clip={avatar?.Clip != null}");
        GetTree().Quit();
    }
}
