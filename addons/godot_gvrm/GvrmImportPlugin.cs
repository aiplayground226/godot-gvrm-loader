// Imports a .gvrm file as a PackedScene whose root is a GvrmAvatar node,
// so a .gvrm can be dragged from the FileSystem dock straight into a 3D scene.
#if TOOLS
using Godot;
using Godot.Collections;

namespace GodotGvrm;

[Tool]
public partial class GvrmImportPlugin : EditorImportPlugin
{
    public override string _GetImporterName() => "aiplayground.gvrm";
    public override string _GetVisibleName() => "GVRM Animated Splat Avatar";
    public override string[] _GetRecognizedExtensions() => ["gvrm"];
    public override string _GetSaveExtension() => "scn";
    public override string _GetResourceType() => "PackedScene";
    public override int _GetPresetCount() => 1;
    public override string _GetPresetName(int presetIndex) => "Default";
    public override float _GetPriority() => 1.0f;
    public override int _GetImportOrder() => 0;

    public override Array<Dictionary> _GetImportOptions(string path, int presetIndex) =>
    [
        new Dictionary { ["name"] = "motion_path", ["default_value"] = "" },
        new Dictionary { ["name"] = "autoplay", ["default_value"] = true },
    ];

    public override Error _Import(string sourceFile, string savePath, Dictionary options,
        Array<string> platformVariants, Array<string> genFiles)
    {
        var avatar = new GvrmAvatar { Name = "GvrmAvatar" };
        avatar.GvrmPath = sourceFile;
        if (options.TryGetValue("motion_path", out var mp)) avatar.MotionPath = mp.AsString();
        if (options.TryGetValue("autoplay", out var ap)) avatar.Playing = ap.AsBool();

        var packed = new PackedScene();
        Error err = packed.Pack(avatar);
        avatar.Free();
        if (err != Error.Ok) return err;
        return ResourceSaver.Save(packed, $"{savePath}.{_GetSaveExtension()}");
    }
}
#endif
