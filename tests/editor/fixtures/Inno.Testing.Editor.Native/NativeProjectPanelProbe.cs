using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Testing.Editor.Native;

/// <summary>
/// Resolves the actual workspace and editing services through public Editor module composition.
/// </summary>
[EditorModule("tests.native-project-panels", order = 2000)]
public sealed class NativeProjectPanelProbe : EditorModule
{
    /// <summary>
    /// Gets the borrowed scene workspace.
    /// </summary>
    public IEditorSceneWorkspace workspace { get; private set; } = null!;

    /// <summary>
    /// Gets the borrowed scene editing service.
    /// </summary>
    public SceneEdits edits { get; private set; } = null!;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        workspace = context.modules.Get<IEditorSceneWorkspace>();
        edits = context.modules.Get<SceneEdits>();
    }
}
