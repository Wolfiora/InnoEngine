using System;
using System.Linq;
using Avalonia.Controls;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Editor.Assets;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector
{
    private readonly AvaloniaViewport m_preview;
    private readonly DiagnosticHub m_previewDiagnostics = new();
    private readonly DiagnosticReporter m_previewReporter;
    private (RenderShaderArtifact artifact, ShaderDefinition definition, MaterialAsset material)? m_previewCandidate;
    private bool m_previewActive;

    private void PreparePreview(
        AvaloniaShaderCompilation compiler,
        RenderShaderArtifact artifact,
        Guid shaderID
    ) {
        PreviewSection.IsVisible = true;
        try
        {
            if (!m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
                || !assets.pipeline.TryLoad(shaderID, out ShaderAsset? shader) || shader is null || shader.isMissing
            ) {
                StopPreview("Preview requires an available Shader.");
                return;
            }
            m_previewCandidate = (artifact, compiler.ReadDefinition(artifact), new MaterialAsset { shader = shader });
            PreviewPlaceholder.IsVisible = false;
            PreviewSurface.IsVisible = true;
        }
        catch (Exception failure) when (IsPreviewFailure(failure))
        {
            StopPreview(failure.Message);
        }
    }

    private void AdvancePreview()
    {
        if (m_checkedCompiler is not { } compiler || m_previewCandidate is not { } candidate)
        {
            return;
        }
        if (!DraftPreview.IsEffectivelyVisible)
        {
            ReleasePreviewTarget();
            return;
        }
        if (TopLevel.GetTopLevel(m_preview) is not { } root || m_preview.Bounds.Width < 1 || m_preview.Bounds.Height < 1)
        {
            return;
        }
        double scale = root.RenderScaling;
        try
        {
            var context = new ShaderPreviewContext(
                new RenderPersistentResourceID(m_preview.id),
                candidate.material,
                candidate.artifact,
                candidate.definition,
                m_previewReporter,
                Math.Clamp((int)Math.Ceiling(m_preview.Bounds.Width * scale), 1, 2048),
                Math.Clamp((int)Math.Ceiling(m_preview.Bounds.Height * scale), 1, 2048)
            );
            m_previewActive = true;
            if (compiler.TryRender(context, out EditorPreviewHandle handle, out string? reason))
            {
                m_preview.DrawPreview(size => compiler.Draw(handle, size));
            }
            if (reason is not null)
            {
                StopPreview(reason);
                return;
            }
            string status = string.Join(
                "\n",
                m_previewDiagnostics.Capture()
                    .SelectMany(report => report.diagnostics)
                    .Select(diagnostic => diagnostic.message)
            );
            SetPreviewStatus(status);
        }
        catch (Exception failure) when (IsPreviewFailure(failure))
        {
            StopPreview(failure.Message);
        }
    }

    private void StopPreview(string reason)
    {
        ReleasePreviewTarget();
        m_previewCandidate = null;
        SetPreviewStatus(reason);
        PreviewPlaceholder.Text = "Preview unavailable";
        PreviewPlaceholder.IsVisible = true;
        PreviewSurface.IsVisible = false;
    }

    private void ClearPreview()
    {
        ReleasePreviewTarget();
        m_previewCandidate = null;
        m_previewReporter.Replace([]);
        PreviewPlaceholder.Text = "Check the draft to render a preview";
        PreviewPlaceholder.IsVisible = true;
        PreviewSurface.IsVisible = false;
        SetPreviewStatus(null);
    }

    private void SetPreviewStatus(string? message)
    {
        PreviewStatus.Text = message;
        PreviewStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void ReleasePreviewTarget()
    {
        if (m_previewActive)
        {
            m_checkedCompiler?.ReleasePreview(m_preview.id);
            m_preview.ReleaseImage();
            m_previewActive = false;
        }
    }

    private bool IsPreviewFailure(Exception failure)
        => new RetirementFailure(failure).FindPending() is null
           && failure is InvalidOperationException or ArgumentException or FormatException;
}
