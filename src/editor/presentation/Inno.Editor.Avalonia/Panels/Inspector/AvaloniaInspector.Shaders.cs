using System;
using Avalonia.Controls;
using Inno.Assets.Pipeline;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly AvaloniaShaderInspector m_shaderInspector;
    private TextBlock? m_shaderHeaderTitle;
    private ShaderGraphInspectionTarget? m_activeShaderSelection;
    private Guid m_requestedShaderCheck;

    internal string? GetShaderCheckUnavailableReason(Guid assetID)
    {
        if (isSelectionLocked && !m_shaderInspector.IsShowing(assetID))
        {
            return "Inspector is locked to another target";
        }
        if (!panel.IsEffectivelyVisible || TopLevel.GetTopLevel(panel) is null)
        {
            return "Show Inspector to check the draft";
        }
        return null;
    }

    internal void RequestShaderCheck(Guid assetID)
    {
        if (GetShaderCheckUnavailableReason(assetID) is null)
        {
            m_requestedShaderCheck = assetID;
        }
    }

    internal void PublishShaderSelection(ShaderGraphInspectionTarget selection)
    {
        // The shared selection holds non-identity objects weakly. Keep its neutral payload alive for the visible interval.
        m_activeShaderSelection = selection;
        m_interactions.SetSelection(selection);
    }

    internal void AdvanceShaderInspector()
    {
        if (m_requestedShaderCheck != Guid.Empty)
        {
            m_shaderInspector.RequestCheck(m_requestedShaderCheck);
            m_requestedShaderCheck = Guid.Empty;
        }
        m_shaderInspector.Advance();
    }

    internal void DisposeShaderInspector()
    {
        m_activeShaderSelection = null;
        m_shaderInspector.Dispose();
    }

    private bool TryRefreshShader(
        object? selected,
        int count
    ) {
        ShaderGraphInspectionTarget? target = selected as ShaderGraphInspectionTarget;
        if (target is null && selected is AssetFileEntry file && count == 1
            && m_interactions.TryGetModule(out ShaderDocuments? documents) && documents is not null
            && documents.TryGet(file, out ShaderDocument source)
        ) {
            target = new ShaderGraphInspectionTarget(new ShaderInspectionSelection(source.id, []), null);
        }
        if (target is null)
        {
            return false;
        }

        ClearAnimationInspector();
        ClearAnimationAssetInspector();
        m_shaderInspector.Show(target);
        if (!m_inspectorProperties.Children.Contains(m_shaderInspector))
        {
            FinishInspectorEdit();
            ClearPropertyDrawers();
            m_inspectorSelection = [];
            m_typeIcons.Clear();
            m_inspectorInputs.Clear();
            m_inspectorProperties.Children.Clear();
            m_shaderHeaderTitle = new EditorIconText { Text = m_shaderInspector.title };
            m_inspectorHeader.Content = CreateInspectorTitleHeader(
                EditorIcon.Create(EditorIcon.SHADER),
                m_shaderHeaderTitle,
                "Shader Graph"
            );
            m_inspectorProperties.Children.Add(m_shaderInspector);
        }
        else if (m_shaderHeaderTitle is { } title)
        {
            title.Text = m_shaderInspector.title;
        }
        return true;
    }
}
