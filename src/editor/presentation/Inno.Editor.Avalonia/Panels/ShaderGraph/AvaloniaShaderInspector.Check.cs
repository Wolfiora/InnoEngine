using System;
using Inno.Core.Collections;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector
{
    private readonly ShaderGraphNodes m_shaderGraphNodes = new();

    private readonly Guid m_checkOwner = Guid.NewGuid();
    private Guid m_checkedToken;
    private AvaloniaShaderCompilation? m_checkedCompiler;
    private GraphDocument? m_checkedDraft;
    private bool m_checkPending;

    private void BeginCheck()
    {
        if (m_snapshot is not { isAvailable: true } snapshot || m_shaderGraphNodes.IsNodeGraph(snapshot.document)
            || m_checkedToken == snapshot.token && m_checkPending
            || !m_interactions.TryGetModule(out AvaloniaShaderCompilation? compiler) || compiler is null
        ) {
            return;
        }
        ClearCheck();
        m_checkedToken = snapshot.token;
        m_checkedCompiler = compiler;
        m_checkPending = true;
        CheckResult.IsVisible = true;
        CheckStatus.Text = "Checking draft…";
    }

    private void AdvanceCheck(Guid shaderID)
    {
        ShaderGraphSnapshot? snapshot = m_snapshot;
        if (m_checkedCompiler is { } current && (m_checkedToken != snapshot?.token
            || !m_interactions.TryGetModule(out AvaloniaShaderCompilation? available) || available != current)
        ) {
            ClearCheck();
        }
        m_checkGraph.IsEnabled = snapshot?.isAvailable == true
                                 && !m_shaderGraphNodes.IsNodeGraph(snapshot.document)
                                 && !m_checkPending
                                 && m_interactions.TryGetModule(out AvaloniaShaderCompilation? _);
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
            ShaderSourceLocation location = diagnostic.location.GetValueOrDefault();
            string stage = location.stage == ShaderStage.None ? string.Empty : $"{location.passName} · {location.stage} · ";
            string text = location.line > 0
                          ? $"{location.assetPath}:{location.line}:{location.column} · {stage}{diagnostic.message}"
                          : stage + diagnostic.message;
            AddInspectorText(CheckDiagnostics, text, secondary: true);
        }
        if (result.state == EditorShaderCompilationState.Succeeded && result.artifact is { } artifact)
        {
            foreach (RenderShaderPassArtifact pass in artifact.passes)
            {
                if (pass.programKind != ShaderProgramKind.Compute)
                {
                    continue;
                }
                foreach (ShaderInterfaceBinding binding in pass.shaderInterface.bindings)
                {
                    string slot = binding.location is { } index ? $" · Slot {index}" : string.Empty;
                    bool storage = binding.bindingKind
                                   is ShaderPropertyBindingKind.StorageTexture or ShaderPropertyBindingKind.StorageBuffer;
                    string access = storage
                                    ? $" · {binding.storageAccess}"
                                    : string.Empty;
                    string text = $"{pass.name} · {binding.id.value} · {binding.bindingKind}{slot}{access}";
                    AddInspectorText(CheckDiagnostics, text, secondary: true);
                }
            }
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
        CheckStatus.Text = null;
        CheckDiagnostics.Children.Clear();
    }
}
