// Editor plugin entry point. Registers the .gvrm importer.
// Godot's C# plugin loader requires the class name to match the script file name.
#if TOOLS
using Godot;

namespace GodotGvrm;

[Tool]
public partial class GvrmEditorPlugin : EditorPlugin
{
    private GvrmImportPlugin? _importer;

    public override void _EnterTree()
    {
        _importer = new GvrmImportPlugin();
        AddImportPlugin(_importer);
    }

    public override void _ExitTree()
    {
        if (_importer != null)
        {
            RemoveImportPlugin(_importer);
            _importer = null;
        }
    }
}
#endif
