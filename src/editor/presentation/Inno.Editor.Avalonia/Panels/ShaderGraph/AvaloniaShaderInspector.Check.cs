using System;
using Inno.Core.Collections;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector
{
    private EditorActionClient? m_checkClient;
    private Guid m_checkOwner;
    private Guid m_checkedToken;
    private ShaderChecks? m_checkedCompiler;
    private bool m_checkPending;

    private void BeginCheck()
    {
        if (m_snapshot is not { isAvailable: true } snapshot || ShaderGraphNodes.IsNodeGraph(snapshot.document)
            || m_checkedToken == snapshot.token && m_checkPending
            || !m_interactions.TryGetModule(out ShaderChecks? compiler) || compiler is null
        ) {
            return;
        }
        ClearCheck();
        if (m_target is null) return;
        m_checkClient = m_interactions.CreateClient();
        EditorActionResult started = m_checkClient.Execute(m_interactions.CreateRequest("shader/check", m_target.selection.assetID));
        if (!started.succeeded)
        {
            CheckResult.IsVisible = true;
            m_checkClient.Dispose();
            m_checkClient = null;
            CheckStatus.Text = started.message;
            return;
        }
        m_checkOwner = Guid.Parse(started.values["checkID"]);
        m_checkedToken = snapshot.token;
        m_checkedCompiler = compiler;
        m_checkPending = true;
        CheckResult.IsVisible = true;
        CheckStatus.Text = "Checking draft…";
    }

    private void AdvanceCheck()
    {
        ShaderGraphSnapshot? snapshot = m_snapshot;
        if (m_checkedCompiler is { } current && (m_checkedToken != snapshot?.token
                                                 || !m_interactions.TryGetModule(out ShaderChecks? available) || available != current)
        ) {
            ClearCheck();
        }
        m_checkGraph.IsEnabled = snapshot?.isAvailable == true
                                 && !ShaderGraphNodes.IsNodeGraph(snapshot.document)
                                 && !m_checkPending
                                 && m_interactions.TryGetModule(out ShaderChecks? _);
        if (!m_checkPending || snapshot is null || m_checkedCompiler is not { } compiler)
        {
            return;
        }
        if (compiler.Read(m_checkOwner) is not { } result)
        {
            ClearCheck();
            return;
        }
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
            PreparePreview();
        }
    }

    private void ClearCheck()
    {
        ClearPreview();
        m_checkClient?.Dispose();
        m_checkClient = null;
        m_checkOwner = Guid.Empty;
        m_checkedCompiler = null;
        m_checkedToken = Guid.Empty;
        m_checkPending = false;
        CheckResult.IsVisible = false;
        CheckStatus.Text = null;
        CheckDiagnostics.Children.Clear();
    }
}
