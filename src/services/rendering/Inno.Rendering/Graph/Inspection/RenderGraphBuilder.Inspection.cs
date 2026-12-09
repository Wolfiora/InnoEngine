using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Rendering;

public sealed partial class RenderGraphBuilder
{
    /// <summary>
    /// Compiles the graph once and projects a detached diagnostic snapshot of the final declarations and schedule.
    /// </summary>
    /// <param name="frameIndex">
    /// The frame identity supplied by the render host.
    /// </param>
    /// <param name="snapshot">
    /// The capture, including declarations and diagnostics when compilation fails.
    /// </param>
    /// <returns>
    /// The same compilation result used by the graphics backend.
    /// </returns>
    [ScriptingApiIgnore]
    public RenderGraphCompileResult CompileWithSnapshot(
        ulong frameIndex,
        out RenderGraphSnapshot snapshot
    ) {
        RenderGraphCompileResult result = CompileCore(out RenderGraphValidationState validation);
        var passes = new List<RenderGraphPassSnapshot>(m_passes.Count);
        var scheduled = new bool[m_passes.Count];
        if (result.succeeded)
        {
            for (int index = 0; index < validation.schedule.Length; index++)
            {
                int declarationIndex = validation.schedule[index];
                passes.Add(CapturePass(m_passes[declarationIndex], index));
                scheduled[declarationIndex] = true;
            }
        }
        for (int index = 0; index < m_passes.Count; index++)
        {
            if (!scheduled[index])
            {
                passes.Add(CapturePass(m_passes[index], null));
            }
        }

        var resources = new List<RenderGraphResourceSnapshot>(m_textures.Count + m_buffers.Count);
        for (int index = 0; index < m_textures.Count; index++)
        {
            RenderTextureRecord texture = m_textures[index];
            int slot = result.graph?.textures[index].physicalSlot ?? -1;
            resources.Add(
                new RenderGraphResourceSnapshot(texture.name, texture.imported, slot >= 0 ? slot : null, texture.descriptor, null)
            );
        }
        for (int index = 0; index < m_buffers.Count; index++)
        {
            RenderBufferRecord buffer = m_buffers[index];
            int slot = result.graph?.buffers[index].physicalSlot ?? -1;
            resources.Add(
                new RenderGraphResourceSnapshot(buffer.name, buffer.imported, slot >= 0 ? slot : null, null, buffer.descriptor)
            );
        }

        snapshot = new RenderGraphSnapshot(
            frameIndex,
            result.succeeded,
            passes.AsReadOnly(),
            resources.AsReadOnly(),
            result.diagnostics,
            result.culledPassCount
        );
        return result;
    }

    private RenderGraphPassSnapshot CapturePass(
        RenderPassRecord pass,
        int? executionIndex
    ) {
        var uses = new RenderGraphResourceUseSnapshot[pass.resources.Count];
        for (int index = 0; index < uses.Length; index++)
        {
            RenderResourceUse use = pass.resources[index];
            uses[index] = new RenderGraphResourceUseSnapshot(
                use.key.isTexture ? use.key.index : m_textures.Count + use.key.index,
                use.access is RenderResourceAccess.Read or RenderResourceAccess.ReadWrite,
                use.access is RenderResourceAccess.Write or RenderResourceAccess.ReadWrite,
                use.kind.ToString()
            );
        }

        var attachments = new RenderGraphAttachmentSnapshot[pass.attachments.Count];
        for (int index = 0; index < attachments.Length; index++)
        {
            RenderAttachment attachment = pass.attachments[index];
            attachments[index] = new RenderGraphAttachmentSnapshot(
                attachment.texture.index,
                attachment.slot,
                attachment.isDepth,
                attachment.mipLevel,
                attachment.arrayLayer,
                attachment.loadAction,
                attachment.storeAction
            );
        }
        return new RenderGraphPassSnapshot(
            pass.name,
            pass.phase,
            pass.kind,
            executionIndex,
            pass.clearsPresentationTarget,
            Array.AsReadOnly(uses),
            Array.AsReadOnly(attachments)
        );
    }
}
