using Godot;

namespace GodotGvrm.Tests;

/// <summary>Checks that a .gvrm imported by the editor plugin becomes a scene that shows the avatar.</summary>
public partial class ImportCheck : Node3D
{
    public override async void _Ready()
    {
        var env = new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.08f, 0.09f, 0.11f), TonemapMode = Godot.Environment.ToneMapper.Linear } };
        AddChild(env);
        var cam = new Camera3D { Fov = 45f, Current = true };
        AddChild(cam);
        cam.LookAtFromPosition(new Vector3(0f, 1.094f, 3.2f), new Vector3(0f, 0.87f, 0f), Vector3.Up);

        string shot = "";
        foreach (var a in OS.GetCmdlineUserArgs()) if (a.StartsWith("--shot=")) shot = a.Substring(7);

        var packed = ResourceLoader.Load<PackedScene>("res://test_assets/avatar.gvrm");
        if (packed == null) { GD.Print("IMPORT_CHECK FAIL: imported scene did not load"); GetTree().Quit(1); return; }
        var node = packed.Instantiate();
        AddChild(node);
        var avatar = node as GvrmAvatar;
        GD.Print("IMPORT_CHECK root=" + node.GetType().Name + " name=" + node.Name + " path=" + (avatar?.GvrmPath ?? "?") + " rig=" + (avatar?.Rig != null));

        for (int i = 0; i < 30; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = GetViewport().GetTexture().GetImage();
        int nonBlack = 0, total = img.GetWidth() * img.GetHeight();
        for (int y = 0; y < img.GetHeight(); y++)
            for (int x = 0; x < img.GetWidth(); x++)
            {
                var c = img.GetPixel(x, y);
                if (c.R + c.G + c.B > 0.35f) nonBlack++;
            }
        if (shot.Length > 0) img.SavePng(shot);
        bool ok = avatar?.Rig != null && nonBlack > total * 0.03;
        GD.Print((ok ? "IMPORT_CHECK PASS" : "IMPORT_CHECK FAIL") + " nonBlack=" + (100.0 * nonBlack / total).ToString("F1") + "% renderer=" + RenderingServer.GetCurrentRenderingMethod());
        GetTree().Quit(ok ? 0 : 1);
    }
}
