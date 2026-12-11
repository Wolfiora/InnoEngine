using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    internal AnimationWorkspace CreateAnimation(EditorContext context)
        => new(context, m_interactions, m_fileBrowser.ResolveDraggedAsset, m_inspector.UpdateAnimationInspection, ShowItemDialog);
}
