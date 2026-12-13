using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Editor.Rendering;

/// <summary>
/// Stages Editor shader artifacts for device validation and preview.
/// </summary>
public sealed partial class EditorRenderTargetArtifactProvider
{
    private readonly Dictionary<Guid, DraftEntry> m_drafts = [];

    internal EditorShaderDraftCompilationSnapshot RequestDraft(
        Guid documentID,
        GraphDocument graph,
        ulong revision,
        RenderShaderVariant variant,
        GraphicsCapabilities capabilities
    ) {
        if (documentID == Guid.Empty)
        {
            throw new ArgumentException("A preview requires a document identity.", nameof(documentID));
        }
        ArgumentNullException.ThrowIfNull(graph);
        lock (m_sync)
        {
            EnsureActive();
            ShaderCompileTarget target = m_shaderCompiler.CreateTarget(capabilities, optimize: false, debugInformation: true);
            if (!m_drafts.TryGetValue(documentID, out DraftEntry? draft))
            {
                m_drafts.Add(documentID, draft = new());
            }
            ShaderEntry entry = draft.compilation;
            string targetVariant = target.key + "\n" + variant.value;
            if (!draft.attempted || draft.revision != revision || draft.assetRevision != m_assets.revision
                || entry.extensionGeneration != m_types.current.version || draft.targetVariant != targetVariant
            ) {
                draft.attempted = true;
                draft.revision = revision;
                draft.assetRevision = m_assets.revision;
                bool environmentChanged = entry.extensionGeneration != m_types.current.version || draft.targetVariant != targetVariant;
                entry.extensionGeneration = m_types.current.version;
                draft.targetVariant = targetVariant;
                try
                {
                    byte[] captured = m_shaderGraphArtifact.Capture(
                        graph,
                        m_types,
                        m_serialization,
                        m_assetSerializationContext.Create(m_assets),
                        (
                            id,
                            _
                        ) =>
                        {
                            if (!m_assets.TryGetInfo(id, out AssetInfo? source)
                                || source is null
                                || source.status != AssetImportStatus.Imported
                            ) {
                                throw new InvalidDataException(
                                    $"Shader function '{id}' has no current successful import. Preview cannot hide its source error with an old bundle."
                                );
                            }
                            using ArtifactLease lease = m_assets.AcquireArtifact(id, ShaderSourceBundle.OUTPUT_NAME);
                            return lease.ReadAllBytes();
                        },
                        (
                            id,
                            _
                        ) =>
                        {
                            if (!m_assets.TryLoad(id, out ShaderAsset? node) || node is null || node.isMissing)
                            {
                                throw new InvalidDataException($"Shader graph node '{id}' has no current successful import.");
                            }
                            return m_shaderGraphArtifact.ReadDocument(m_shaderGraphArtifact.Read(node, m_assets), m_serialization);
                        },
                        m_lifetime.Token
                    );
                    string hash = m_shaderGraphArtifact.GetSemanticHash(captured, m_serialization);
                    if (environmentChanged || entry.semanticHash != hash)
                    {
                        Retire(entry.pending, entry.cancellation);
                        entry.pending = null;
                        entry.cancellation = CancellationTokenSource.CreateLinkedTokenSource(m_lifetime.Token);
                        entry.semanticHash = hash;
                        entry.pending = RunOwnedAsync(token => m_shaderCompiler.CompileGraphAsync(
                            captured,
                            target,
                            variant,
                            m_types,
                            m_serialization,
                            m_assetSerializationContext.Create(m_assets),
                            token
                        ), entry.cancellation.Token);
                    }
                }
                catch (Exception failure) when (new RetirementFailure(failure).FindPending() is null)
                {
                    Retire(entry.pending, entry.cancellation);
                    entry.pending = null;
                    entry.cancellation = null;
                    entry.semanticHash = string.Empty;
                    entry.latestSucceeded = false;
                    entry.sourceDiagnostics = [new ShaderDiagnostic("SHADER_PREVIEW_CAPTURE", DiagnosticSeverity.Error, failure.Message)];
                }
            }
            if (entry.pending is { IsCompleted: true } pending)
            {
                if (pending.Exception is Exception failure && new RetirementFailure(failure).FindPending() is not null)
                {
                    throw failure;
                }
                entry.pending = null;
                entry.cancellation?.Dispose();
                entry.cancellation = null;
                ShaderCompilationResult result = pending.IsCompletedSuccessfully ? pending.Result : new ShaderCompilationResult(
                    null,
                    [new ShaderDiagnostic(
                        "SHADER_PREVIEW_COMPILE",
                        DiagnosticSeverity.Error,
                        pending.Exception?.GetBaseException().Message ?? "Preview compilation cancelled."
                    )]
                );
                entry.latestSucceeded = result.succeeded;
                entry.sourceDiagnostics = Array.AsReadOnly(result.diagnostics.ToArray());
                if (result.succeeded)
                {
                    entry.artifact = result.artifact!.CreateRuntimeArtifact();
                }
            }
            return new(
                entry.pending is not null
                ? EditorShaderCompilationState.Compiling
                : entry.latestSucceeded ? EditorShaderCompilationState.Succeeded : EditorShaderCompilationState.Failed,
                entry.artifact is not null && (entry.pending is not null || !entry.latestSucceeded),
                entry.sourceDiagnostics,
                entry.artifact
            );
        }
    }

    internal void ReleaseDraft(Guid documentID)
    {
        lock (m_sync)
        {
            EnsureActive();
            if (!m_drafts.Remove(documentID, out DraftEntry? draft))
            {
                return;
            }
            Retire(draft.compilation.pending, draft.compilation.cancellation);
        }
    }

    private sealed class DraftEntry
    {
        internal readonly ShaderEntry compilation = new();
        internal bool attempted;
        internal ulong revision;
        internal long assetRevision;
        internal string targetVariant = string.Empty;
    }
}
