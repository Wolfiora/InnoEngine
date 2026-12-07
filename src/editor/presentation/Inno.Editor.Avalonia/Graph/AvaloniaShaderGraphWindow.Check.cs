using System;
using Inno.Core.Graphs;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphWindow
{
    private readonly Guid m_checkOwner = Guid.NewGuid();
    private Guid m_checkedToken;
    private AvaloniaShaderCompilation? m_checkedCompiler;
    private GraphDocument? m_checkedDraft;
    private bool m_checkPending;

    private void BeginCheck()
    {
        if (m_snapshot is not { isAvailable: true } snapshot || m_checkedToken == snapshot.token && m_checkPending
            || !m_interactions.TryGetModule(out AvaloniaShaderCompilation? compiler) || compiler is null
        ) {
            return;
        }
        ClearCheck();
        m_checkedToken = snapshot.token;
        m_checkedCompiler = compiler;
        m_checkPending = true;
        ShowGraphInspector.IsChecked = true;
        CheckResult.IsVisible = true;
        CheckStatus.Text = "Checking draft…";
    }

    private void AdvanceCheck(Guid shaderID = default)
    {
        ShaderGraphSnapshot? snapshot = m_snapshot;
        CheckGraph.IsEnabled = snapshot?.isAvailable == true
                               && !ShaderGraphNodes.IsNodeGraph(snapshot.document)
                               && !m_checkPending
                               && m_interactions.TryGetModule(out AvaloniaShaderCompilation? _);
        if (m_checkedToken != snapshot?.token && m_checkedCompiler is not null)
        {
            ClearCheck();
        }
        if (!m_checkPending || snapshot is null || m_checkedCompiler is not { } compiler)
        {
            return;
        }
        if (m_checkedDraft is null)
        {
            try
            {
                m_checkedDraft = compiler.PrepareDraft(snapshot.document);
            }
            catch (Exception failure) when (IsPreviewFailure(failure))
            {
                m_checkedDraft = snapshot.document;
            }
        }
        EditorShaderDraftCompilationSnapshot result = compiler.Check(m_checkOwner, m_checkedDraft, snapshot.revision);
        if (result.state == EditorShaderCompilationState.Compiling)
        {
            return;
        }
        m_checkPending = false;
        CheckStatus.Text = result.state == EditorShaderCompilationState.Succeeded ? "Draft compiled successfully." : "Draft compilation failed.";
        foreach (ShaderDiagnostic diagnostic in result.diagnostics)
        {
            AddInspectorText(CheckDiagnostics, diagnostic.message, secondary: true);
        }
        if (result.state == EditorShaderCompilationState.Succeeded && result.artifact is { } artifact)
        {
            PreparePreview(compiler, artifact, shaderID);
        }
    }

    private void ClearCheck()
    {
        ClearPreview();
        m_checkedCompiler?.Release(m_checkOwner);
        m_checkedCompiler = null;
        m_checkedDraft = null;
        m_checkedToken = Guid.Empty;
        m_checkPending = false;
        CheckResult.IsVisible = false;
        CheckDiagnostics.Children.Clear();
    }
}
