using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Annotations;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly ContentControl m_animationInspector = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private AnimationWorkspace? m_animationWorkspace;
    private TextBlock? m_animationHeaderTitle;
    private Button? m_animationApply;
    private AnimationWorkspace.AnimationInspection? m_animationPresentation;

    internal void DisposeAnimationInspector()
    {
        m_animationInspector.Content = null;
        m_animationPresentation = null;
        m_animationWorkspace?.Dispose();
    }

    internal void UpdateAnimationInspection(
        AnimationWorkspace workspace,
        AnimationInspectionTarget? previous,
        bool publish
    ) {
        AnimationInspectionTarget? current = workspace.inspectionTarget;
        if (current is null)
        {
            if (!ReferenceEquals(workspace, m_animationWorkspace))
            {
                return;
            }
            m_animationWorkspace = null;
            ClearAnimationInspector();
            if (previous is not null && ReferenceEquals(m_interactions.selection.selectedTarget, previous))
            {
                m_interactions.SetSelection(null);
            }
        }
        else
        {
            m_animationWorkspace = workspace;
            if (workspace.inspectionContent is null)
            {
                m_animationInspector.Content = null;
                m_animationPresentation = null;
                if (m_animationHeaderTitle is not null)
                {
                    SetInspectorHeaderActions(null);
                }
                m_requestRefresh();
                return;
            }
            object? selected = m_interactions.selection.selectedTarget;
            if ((publish || (previous is not null && ReferenceEquals(selected, previous))) && !ReferenceEquals(selected, current))
            {
                m_interactions.SetSelection(current);
            }
        }
        if (m_animationInspector.Parent is not null || publish)
        {
            m_requestRefresh();
        }
    }

    private bool TryRefreshAnimation(object? selected)
    {
        if (selected is not AnimationInspectionTarget target)
        {
            ClearAnimationInspector();
            return false;
        }
        AnimationWorkspace? workspace = m_animationWorkspace;
        bool current = workspace?.inspectionTarget == target;
        string title = current ? workspace!.inspectionTitle : m_animationHeaderTitle?.Text ?? "Animation";
        if (!m_inspectorProperties.Children.Contains(m_animationInspector))
        {
            FinishInspectorEdit();
            ClearPropertyDrawers();
            m_inspectorSelection = [];
            m_typeIcons.Clear();
            m_inspectorInputs.Clear();
            m_inspectorProperties.Children.Clear();
            m_animationHeaderTitle = InspectorLabel(title);
            m_animationApply = new Button
            {
                Classes = { "inspector-asset-action" },
                Content = "Apply",
                HorizontalAlignment = HorizontalAlignment.Right
            };
            m_animationApply.Click += (
                _,
                _
            ) => m_animationPresentation?.apply?.Invoke();
            m_inspectorHeader.Content = CreateInspectorTitleHeader(
                EditorIcons.Create(EditorIcons.Resolve(IconIDs.ANIMATION)),
                m_animationHeaderTitle,
                "Animation"
            );
            m_inspectorProperties.Children.Add(m_animationInspector);
        }
        else if (m_animationHeaderTitle is { } heading)
        {
            heading.Text = title;
        }
        AnimationWorkspace.AnimationInspection? presentation = null;
        if (current && !isSelectionLocked)
        {
            workspace!.ClearPinnedInspection();
            presentation = workspace.inspectionContent;
        }
        else if (isSelectionLocked)
        {
            presentation = workspace?.ResolvePinnedInspection(target);
        }
        m_animationPresentation = presentation;
        SetInspectorHeaderActions(presentation?.apply is null ? null : m_animationApply);
        if (presentation is not null)
        {
            m_animationInspector.Content = presentation.content;
        }
        else if (m_animationInspector.Content is not TextBlock)
        {
            m_animationInspector.Content = new TextBlock
            {
                Classes = { "secondary", "document-inspector" },
                Text = "Open the Animation document to inspect this selection.",
                TextWrapping = TextWrapping.Wrap
            };
        }
        return true;
    }

    private void ClearAnimationInspector()
    {
        m_animationInspector.Content = null;
        m_animationPresentation = null;
        m_animationApply = null;
        if (m_animationHeaderTitle is not null)
        {
            SetInspectorHeaderActions(null);
        }
        m_animationHeaderTitle = null;
        m_animationWorkspace?.ClearPinnedInspection();
    }
}
