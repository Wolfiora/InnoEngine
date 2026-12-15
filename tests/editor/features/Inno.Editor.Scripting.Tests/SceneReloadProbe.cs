using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Scripting.Tests;

[EditorModule("tests.scene-reload-probe", order = 102)]
public sealed class SceneReloadProbe : EditorModule
{

    public static IEditorSceneWorkspace? workspace { get; private set; }

    public static void Reset() => workspace = null;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        IEditorSceneWorkspace sceneWorkspace = context.modules.Get<IEditorSceneWorkspace>();
        workspace = sceneWorkspace;
    }
}
