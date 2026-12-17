using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Scripting.Tests;

[EditorModule("tests.scene-reload-probe", order = 102)]
public sealed class SceneReloadProbe : EditorModule
{
    public IEditorSceneWorkspace? workspace { get; private set; }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => workspace = context.modules.Get<IEditorSceneWorkspace>();
}
