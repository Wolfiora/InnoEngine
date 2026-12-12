using System;
using Avalonia.Controls;
using Inno.Editor.Animation;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(AnimationDocuments.PANEL_ID, "Animation", order: 320, defaultOpen: false, menuPath: "Authoring")]
[Icon(IconIDs.ANIMATION)]
internal sealed class AnimationPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AnimationWorkspace>
{
    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    /// <inheritdoc/>
    protected override AnimationWorkspace CreateView(EditorContext context) => workbench().CreateAnimation(context);

    internal override void DrawControl(Control view) => ((AnimationWorkspace)view).Advance();
}
