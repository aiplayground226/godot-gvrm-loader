using Godot;
using System;

namespace GodotGvrm.Demo;

/// <summary>
/// Demo: a .gvrm avatar, an orbit camera and an animation picker.
/// Uses the first .gvrm file found in res://test_assets (or --gvrm=res://path/to/file.gvrm).
/// </summary>
public partial class GvrmDemo : Node3D
{
    private GvrmAvatar _avatar = null!;
    private Camera3D _cam = null!;
    private OptionButton _animPick = null!;
    private HSlider _timeSlider = null!;
    private CheckButton _playToggle = null!;
    private Label _status = null!;
    private string _gvrmPath = "";

    private float _yaw = 0f;
    private float _pitch = 0.08f;
    private float _dist = 3.2f;
    private readonly Vector3 _target = new(0f, 0.87f, 0f);
    private bool _dragging;
    private bool _userSeeking;
    private double _seekTime = -1;

    [Export] public string ScreenshotPath { get; set; } = "";

    private static string FindGvrm()
    {
        foreach (var a in OS.GetCmdlineUserArgs())
            if (a.StartsWith("--gvrm=")) return a.Substring(7);
        using var dir = DirAccess.Open("res://test_assets");
        if (dir == null) return "";
        var names = new System.Collections.Generic.List<string>();
        foreach (var f in dir.GetFiles())
        {
            string n = f.EndsWith(".remap") ? f.Substring(0, f.Length - 6) : f;
            if (n.EndsWith(".gvrm", StringComparison.OrdinalIgnoreCase)) names.Add(n);
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names.Count > 0 ? "res://test_assets/" + names[0] : "";
    }

    public override void _Ready()
    {
        var env = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color(0.08f, 0.09f, 0.11f),
                TonemapMode = Godot.Environment.ToneMapper.Linear,
            }
        };
        AddChild(env);

        _cam = new Camera3D { Fov = 45f, Near = 0.05f, Far = 100f, Current = true };
        AddChild(_cam);

        _gvrmPath = FindGvrm();
        _avatar = new GvrmAvatar { Name = "Avatar" };
        AddChild(_avatar);
        if (_gvrmPath.Length > 0) _avatar.GvrmPath = _gvrmPath;
        else GD.Print("DEMO: no .gvrm file found in res://test_assets. Add one (for example made with PoCoRA, https://gvrm.dev/pocora).");

        BuildUi();

        int anim = 1;
        foreach (var a in OS.GetCmdlineUserArgs())
        {
            if (a.StartsWith("--shot=")) ScreenshotPath = a.Substring(7);
            else if (a.StartsWith("--anim=")) int.TryParse(a.Substring(7), out anim);
            else if (a.StartsWith("--yaw=")) float.TryParse(a.Substring(6), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _yaw);
            else if (a.StartsWith("--seek=")) double.TryParse(a.Substring(7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _seekTime);
        }
        _animPick.Selected = anim;
        ApplyAnimation(anim);
        _yaw = Mathf.DegToRad(_yaw);
        UpdateCamera();

        if (!string.IsNullOrEmpty(ScreenshotPath)) _ = CaptureLater();
    }

    private async System.Threading.Tasks.Task CaptureLater()
    {
        for (int i = 0; i < 30; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (_seekTime >= 0)
        {
            _avatar.Playing = false;
            _avatar.Seek(_seekTime);
            for (int i = 0; i < 5; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = GetViewport().GetTexture().GetImage();
        img.SavePng(ScreenshotPath);
        GD.Print($"DEMO_SHOT {ScreenshotPath} renderer={RenderingServer.GetCurrentRenderingMethod()} fps={Engine.GetFramesPerSecond()} err={_avatar.LastError}");
        GetTree().Quit();
    }

    private void BuildUi()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        var panel = new PanelContainer { Position = new Vector2(12, 12) };
        layer.AddChild(panel);
        var box = new VBoxContainer();
        panel.AddChild(box);

        box.AddChild(new Label { Text = "Godot GVRM Animated Splat Loader" });
        box.AddChild(new Label { Text = "Ben RandomJoe / AI Playground LLC, assisted by Grok" });
        box.AddChild(new Label { Text = _gvrmPath.Length > 0 ? "Avatar: " + _gvrmPath.GetFile() : "No .gvrm in test_assets - add one" });

        box.AddChild(new Label { Text = "Animation" });
        _animPick = new OptionButton();
        _animPick.AddItem("Bind pose (as scanned)");
        _animPick.AddItem("Dance (dance.fbx)");
        _animPick.AddItem("T-pose (skeleton rest)");
        _animPick.AddItem("Arms raised");
        _animPick.Selected = 1;
        _animPick.ItemSelected += i => ApplyAnimation((int)i);
        box.AddChild(_animPick);

        _playToggle = new CheckButton { Text = "Play", ButtonPressed = true };
        _playToggle.Toggled += on => { _avatar.Playing = on; };
        box.AddChild(_playToggle);

        _timeSlider = new HSlider { MinValue = 0, MaxValue = 4, Step = 0.01, CustomMinimumSize = new Vector2(240, 16) };
        _timeSlider.DragStarted += () => _userSeeking = true;
        _timeSlider.DragEnded += _ => _userSeeking = false;
        _timeSlider.ValueChanged += v =>
        {
            if (!_userSeeking) return;
            _avatar.Seek(v);
        };
        box.AddChild(_timeSlider);

        _status = new Label { Text = "" };
        box.AddChild(_status);
        box.AddChild(new Label { Text = "Drag: orbit   Wheel: zoom" });
    }

    private void ApplyAnimation(int idx)
    {
        var a = _avatar;
        a.SkinEnabled = idx != 0;
        a.ClearMotion();
        a.Rig?.Skeleton.ResetNormalizedPose();
        if (idx == 1)
        {
            a.MotionPath = "res://test_assets/dance.fbx";
            a.Playing = _playToggle.ButtonPressed;
        }
        else if (idx == 3 && a.Rig != null)
        {
            a.Rig.Skeleton.SetNormalizedRotation("leftUpperArm", System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, 1.1f));
            a.Rig.Skeleton.SetNormalizedRotation("rightUpperArm", System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, -1.1f));
        }
        a.Rig?.Update();
    }

    public override void _Process(double delta)
    {
        if (_avatar?.Clip != null && !_userSeeking)
        {
            _timeSlider.MaxValue = Math.Max(0.01, _avatar.MotionDuration);
            _timeSlider.SetValueNoSignal(_avatar.MotionTime % Math.Max(0.01, _avatar.MotionDuration));
        }
        if (_status != null)
        {
            string e = string.IsNullOrEmpty(_avatar?.LastError) ? "" : " | " + _avatar.LastError;
            _status.Text = $"renderer: {RenderingServer.GetCurrentRenderingMethod()}  fps: {Engine.GetFramesPerSecond()}{e}";
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left) _dragging = mb.Pressed;
            if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp) { _dist = Math.Max(1.0f, _dist * 0.9f); UpdateCamera(); }
            if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown) { _dist = Math.Min(12f, _dist * 1.1f); UpdateCamera(); }
        }
        else if (@event is InputEventMouseMotion mm && _dragging)
        {
            _yaw -= mm.Relative.X * 0.008f;
            _pitch = Math.Clamp(_pitch + mm.Relative.Y * 0.008f, -1.2f, 1.2f);
            UpdateCamera();
        }
    }

    private void UpdateCamera()
    {
        float cp = MathF.Cos(_pitch);
        var pos = _target + new Vector3(MathF.Sin(_yaw) * cp, MathF.Sin(_pitch), MathF.Cos(_yaw) * cp) * _dist;
        _cam.LookAtFromPosition(pos, _target, Vector3.Up);
    }
}
