using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

/// <summary>
/// Produces target-specific render artifacts from imported authoring assets without exposing source access
/// to the backend-neutral render runtime.
/// </summary>
public sealed partial class EditorRenderTargetArtifactProvider : IRenderTargetArtifactProvider, IDisposable
{
    private readonly object m_sync = new();
    private readonly AssetPipeline m_assets;
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;
    private readonly ShaderCompiler m_shaderCompiler;
    private readonly ITextureTargetCompiler m_textureCompiler;
    private readonly IDiagnosticReporter m_diagnostics;
    private readonly CancellationTokenSource m_lifetime = new();
    private readonly LifetimeScope m_work = new();
    private readonly Dictionary<ShaderKey, ShaderEntry> m_shaders = [];
    private readonly Dictionary<TextureKey, TextureEntry> m_textures = [];
    private bool m_disposed;
    private bool m_stopping;

    /// <summary>
    /// Creates an Editor artifact provider backed by explicit shader and texture toolchains.
    /// </summary>
    /// <param name="assets">
    /// The authoring asset pipeline that owns source mounts.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns active Shader contracts.
    /// </param>
    /// <param name="types">
    /// The shared authoring type generation owner for graph and source extensions.
    /// </param>
    /// <param name="shaderCompiler">
    /// The compiler that turns backend-neutral shader IR into device target programs.
    /// </param>
    /// <param name="textureCompiler">
    /// The compiler that turns artist texture sources into portable KTX artifacts.
    /// </param>
    /// <param name="diagnostics">
    /// The sink that receives compilation and last-good fallback diagnostics.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when any required service is null.
    /// </exception>
    public EditorRenderTargetArtifactProvider(
        AssetPipeline assets,
        SerializationRegistry serialization,
        TypeCatalog types,
        ShaderCompiler shaderCompiler,
        ITextureTargetCompiler textureCompiler,
        IDiagnosticReporter diagnostics
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(shaderCompiler);
        ArgumentNullException.ThrowIfNull(textureCompiler);
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_assets = assets;
        m_serialization = serialization;
        m_types = types;
        m_shaderCompiler = shaderCompiler;
        m_textureCompiler = textureCompiler;
        m_diagnostics = diagnostics;
    }

    /// <summary>
    /// Gets the number of requested shader and texture artifacts that are still compiling for their first use.
    /// </summary>
    /// <remarks>
    /// Content that depends on these artifacts is absent from rendered output until they are ready.
    /// </remarks>
    public int pendingArtifacts
    {
        get
        {
            lock (m_sync)
            {
                return m_shaders.Values.Count(static entry => entry.artifact is null && entry.pending is not null)
                       + m_textures.Values.Count(static entry => entry.artifact is null && entry.pending is not null);
            }
        }
    }

    /// <summary>
    /// Returns a matching compiled shader when available and schedules a new candidate when source state changed.
    /// </summary>
    /// <param name="shader">
    /// The imported backend-neutral shader asset.
    /// </param>
    /// <param name="variant">
    /// The exact material keyword selection.
    /// </param>
    /// <param name="capabilities">
    /// The active device capability snapshot used to select the target compiler profile.
    /// </param>
    /// <param name="artifact">
    /// Receives the current candidate or the last-good artifact while a replacement is compiling.
    /// </param>
    /// <returns>
    /// <see cref="RenderTargetArtifactStatus.Ready"/> when a current or last-good artifact is usable;
    /// otherwise, the exact pending or failed state of the first candidate.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this provider has been disposed.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="shader"/> or <paramref name="capabilities"/> is <see langword="null"/>.
    /// </exception>
    public RenderTargetArtifactStatus GetShaderArtifact(
        ShaderAsset shader,
        RenderShaderVariant variant,
        GraphicsCapabilities capabilities,
        out RenderShaderArtifact? artifact
    ) {
        ArgumentNullException.ThrowIfNull(shader);
        ArgumentNullException.ThrowIfNull(capabilities);
        lock (m_sync)
        {
            EnsureActive();
            ShaderCompileTarget target = m_shaderCompiler.CreateTarget(
                capabilities,
                optimize: false,
                debugInformation: true
            );
            var key = new ShaderKey(shader.identity.persistentID, target.key, variant.value);
            if (!m_shaders.TryGetValue(key, out ShaderEntry? entry))
            {
                entry = new ShaderEntry();
                m_shaders.Add(key, entry);
            }
            long generation = m_types.current.version;
            if (entry.attemptedContentVersion != shader.contentVersion || entry.extensionGeneration != generation)
            {
                string semanticHash = ShaderGraphArtifact.GetSemanticHash(ShaderGraphArtifact.Read(shader, m_assets), m_serialization);
                if (entry.semanticHash != semanticHash || entry.extensionGeneration != generation)
                {
                    StartShader(shader, target, variant, entry);
                    entry.semanticHash = semanticHash;
                }
                entry.attemptedContentVersion = shader.contentVersion;
                entry.extensionGeneration = generation;
            }
            CompleteShader(key, entry);
            artifact = entry.artifact;
            return artifact is not null
                   ? RenderTargetArtifactStatus.Ready
                   : entry.status;
        }
    }

    /// <summary>
    /// Reads and validates the shader definition value from its authoritative source.
    /// </summary>
    /// <param name="artifact">
    /// The resolved immutable artifact payload returned to the caller.
    /// </param>
    /// <returns>
    /// The validated shader definition that represents the completed operation.
    /// </returns>
    public ShaderDefinition ReadShaderDefinition(RenderShaderArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        EnsureActive();
        return m_serialization.Deserialize<ShaderDefinition>(
            artifact.definitionData.Span,
            AssetSerializationContext.Create(m_assets)
        );
    }

    /// <summary>
    /// Schedules compilation if required and reports saving-independent state for the exact shader, variant and device target.
    /// </summary>
    /// <param name="shader">
    /// Current imported shader.
    /// </param>
    /// <param name="variant">
    /// Selected keyword variant.
    /// </param>
    /// <param name="capabilities">
    /// Current device capabilities.
    /// </param>
    /// <returns>
    /// A detached status and diagnostic snapshot; last-good is explicit and never implies current-source success.
    /// </returns>
    public EditorShaderCompilationSnapshot RequestShaderCompilation(
        ShaderAsset shader,
        RenderShaderVariant variant,
        GraphicsCapabilities capabilities
    ) {
        lock (m_sync)
        {
            _ = GetShaderArtifact(shader, variant, capabilities, out _);
            ShaderCompileTarget target = m_shaderCompiler.CreateTarget(capabilities, optimize: false, debugInformation: true);
            ShaderEntry entry = m_shaders[new ShaderKey(shader.identity.persistentID, target.key, variant.value)];
            return new(
                entry.pending is not null
                ? EditorShaderCompilationState.Compiling
                : entry.latestSucceeded
                  ? EditorShaderCompilationState.Succeeded
                  : EditorShaderCompilationState.Failed,
                entry.artifact is not null && (entry.pending is not null || !entry.latestSucceeded),
                entry.sourceDiagnostics
            );
        }
    }

    /// <summary>
    /// Returns a matching compiled texture when available and schedules a replacement when source state changed.
    /// </summary>
    /// <param name="texture">
    /// The imported texture asset whose authoring source is compiled.
    /// </param>
    /// <param name="artifact">
    /// Receives the current candidate or the last-good KTX artifact while a replacement is compiling.
    /// </param>
    /// <returns>
    /// <see cref="RenderTargetArtifactStatus.Ready"/> when a current or last-good KTX artifact is usable;
    /// otherwise, the exact pending or failed state of the first candidate.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this provider has been disposed.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="texture"/> is <see langword="null"/>.
    /// </exception>
    public RenderTargetArtifactStatus GetTextureArtifact(
        RenderTextureArtifactReference texture,
        out ReadOnlyMemory<byte> artifact
    ) {
        if (texture.assetID == Guid.Empty || string.IsNullOrWhiteSpace(texture.slot.id))
        {
            throw new ArgumentException("A valid texture artifact reference is required.", nameof(texture));
        }
        lock (m_sync)
        {
            EnsureActive();
            var key = new TextureKey(texture.assetID, texture.slot.id, texture.slot.colorSpace);
            if (!m_textures.TryGetValue(key, out TextureEntry? entry))
            {
                entry = new TextureEntry();
                m_textures.Add(key, entry);
            }
            CompleteTexture(key, entry);
            if (entry.attemptedContentVersion != texture.contentRevision)
            {
                StartTexture(texture, entry);
            }
            artifact = entry.artifact ?? ReadOnlyMemory<byte>.Empty;
            return !artifact.IsEmpty
                   ? RenderTargetArtifactStatus.Ready
                   : entry.status;
        }
    }

    /// <summary>
    /// Cancels pending toolchain work and releases every cached authoring artifact.
    /// </summary>
    public void Dispose()
    {
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            m_stopping = true;
            m_lifetime.Cancel();
            foreach (DraftEntry draft in m_drafts.Values)
            {
                Retire(draft.compilation.pending, draft.compilation.cancellation);
            }
            m_drafts.Clear();
            foreach (ShaderEntry entry in m_shaders.Values)
            {
                Retire(entry.pending, entry.cancellation);
                entry.cancellation = null;
                ClearDiagnostics(entry.diagnostics);
            }
            foreach (TextureEntry entry in m_textures.Values)
            {
                Retire(entry.pending, entry.cancellation);
                entry.cancellation = null;
                ClearDiagnostics(entry.diagnostics);
            }
            m_work.Dispose();
            m_shaders.Clear();
            m_textures.Clear();
            m_lifetime.Dispose();
            m_disposed = true;
        }
    }

    private void StartShader(
        ShaderAsset shader,
        ShaderCompileTarget target,
        RenderShaderVariant variant,
        ShaderEntry entry
    ) {
        Retire(entry.pending, entry.cancellation);
        entry.pending = null;
        entry.cancellation = CancellationTokenSource.CreateLinkedTokenSource(m_lifetime.Token);
        entry.attemptedContentVersion = shader.contentVersion;
        entry.status = entry.artifact is null
                       ? RenderTargetArtifactStatus.Pending
                       : RenderTargetArtifactStatus.Ready;
        try
        {
            CancellationToken token = entry.cancellation.Token;
            entry.pending = RunOwnedAsync(token => m_shaderCompiler.CompileGraphAsync(
                shader,
                target,
                variant,
                m_types,
                m_serialization,
                AssetSerializationContext.Create(m_assets),
                m_assets,
                token
            ), token);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            entry.cancellation.Dispose();
            entry.cancellation = null;
            entry.pending = Task.FromResult(
                new ShaderCompilationResult(
                    null,
                    [new ShaderDiagnostic("SHADER_COMPILE_EXCEPTION", DiagnosticSeverity.Error, exception.Message)]
                )
            );
        }
    }

    private void CompleteShader(
        ShaderKey key,
        ShaderEntry entry
    ) {
        Task<ShaderCompilationResult>? pending = entry.pending;
        if (pending is null || !pending.IsCompleted)
        {
            return;
        }
        if (pending.Exception is Exception failure && RetirementPendingException.Find(failure) is not null)
        {
            throw failure;
        }
        entry.pending = null;
        entry.cancellation?.Dispose();
        entry.cancellation = null;
        if (pending.IsCanceled)
        {
            return;
        }
        ShaderCompilationResult result = pending.IsCompletedSuccessfully
            ? pending.Result
            : new ShaderCompilationResult(
                null,
                [new ShaderDiagnostic(
                    "SHADER_COMPILE_EXCEPTION",
                    DiagnosticSeverity.Error,
                    pending.Exception?.GetBaseException().Message ?? "Shader compilation failed without an exception."
                )]
            );
        entry.latestSucceeded = result.succeeded;
        entry.sourceDiagnostics = Array.AsReadOnly(result.diagnostics.ToArray());
        List<Diagnostic> diagnostics = result.diagnostics
            .Select(diagnostic => new Diagnostic(
                diagnostic.code,
                diagnostic.message,
                diagnostic.severity == DiagnosticSeverity.Error
                ? DiagnosticSeverity.Error
                : diagnostic.severity == DiagnosticSeverity.Warning
                  ? DiagnosticSeverity.Warning
                  : DiagnosticSeverity.Info,
                diagnostic.location?.assetPath ?? key.shaderID.ToString("D")
            ))
            .ToList();
        if (result.succeeded)
        {
            entry.artifact = result.artifact!.CreateRuntimeArtifact();
            entry.status = RenderTargetArtifactStatus.Ready;
        }
        else if (entry.artifact is not null)
        {
            diagnostics.Add(
                new Diagnostic(
                    "RENDER_SHADER_USING_LAST_GOOD",
                    $"Shader '{key.shaderID:D}' kept its last-good target artifact.",
                    DiagnosticSeverity.Warning,
                    key.shaderID.ToString("D")
                )
            );
            entry.status = RenderTargetArtifactStatus.Ready;
        }
        else
        {
            entry.status = RenderTargetArtifactStatus.Failed;
        }
        ReplaceDiagnostics(entry.diagnostics, diagnostics);
    }

    private void StartTexture(
        RenderTextureArtifactReference texture,
        TextureEntry entry
    ) {
        Retire(entry.pending, entry.cancellation);
        entry.pending = null;
        entry.cancellation = CancellationTokenSource.CreateLinkedTokenSource(m_lifetime.Token);
        entry.attemptedContentVersion = texture.contentRevision;
        entry.status = entry.artifact is null
                       ? RenderTargetArtifactStatus.Pending
                       : RenderTargetArtifactStatus.Ready;
        try
        {
            CancellationToken token = entry.cancellation.Token;
            entry.pending = RunOwnedAsync(async token =>
            {
                using ArtifactLease lease = m_assets.AcquireArtifact(texture.assetID, texture.slot.sourceOutputName);
                return await Task.Run(
                    async () =>
                    {
                        using Stream encoded = lease.OpenRead();
                        return await m_textureCompiler.CompileKtxAsync(
                            encoded,
                            texture.slot.colorSpace,
                            token
                        ).ConfigureAwait(false);
                    }
                ).ConfigureAwait(false);
            }, token);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            entry.cancellation.Dispose();
            entry.cancellation = null;
            entry.pending = Task.FromException<byte[]>(exception);
        }
    }

    private void CompleteTexture(
        TextureKey key,
        TextureEntry entry
    ) {
        Task<byte[]>? pending = entry.pending;
        if (pending is null || !pending.IsCompleted)
        {
            return;
        }
        if (pending.Exception is Exception failure && RetirementPendingException.Find(failure) is not null)
        {
            throw failure;
        }
        entry.pending = null;
        entry.cancellation?.Dispose();
        entry.cancellation = null;
        if (pending.IsCompletedSuccessfully && pending.Result.Length > 0)
        {
            entry.artifact = pending.Result;
            entry.status = RenderTargetArtifactStatus.Ready;
            ClearDiagnostics(entry.diagnostics);
            return;
        }
        if (pending.IsCanceled)
        {
            return;
        }
        string message = pending.IsCompletedSuccessfully
                         ? "The texture compiler produced an empty target artifact."
                         : pending.Exception?.GetBaseException().Message ?? "Texture compilation failed without an exception.";
        ReplaceDiagnostics(entry.diagnostics, [new Diagnostic(
            "RENDER_TEXTURE_PREWARM_FAILED",
            $"Texture '{key.textureID:D}' kept its last-good target artifact: {message}",
            DiagnosticSeverity.Error,
            key.textureID.ToString("D")
        )]);
        entry.status = entry.artifact is null
                       ? RenderTargetArtifactStatus.Failed
                       : RenderTargetArtifactStatus.Ready;
    }

    private AssetSourceMount GetMount(AssetSourceID source)
        => m_assets.sourceMounts.FirstOrDefault(mount => mount.id == source)
           ?? throw new InvalidOperationException($"Asset source mount '{source}' is not active.");

    private Task<T> RunOwnedAsync<T>(
        Func<CancellationToken, ValueTask<T>> operation,
        CancellationToken cancellationToken
    ) {
        // Admit before starting work or acquiring leases. Ordinary compilation errors are data;
        // retirement-pending failures stay in the lifetime and retain every dependent owner.
        return UnwrapAsync(
            m_work.RunAsync<(T value, Exception? failure)>(async cancellation =>
            {
                try
                {
                    return (await operation(cancellation).ConfigureAwait(false), null);
                }
                catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
                {
                    return (default!, failure);
                }
            }, cancellationToken)
        );

        static async Task<T> UnwrapAsync(Task<(T value, Exception? failure)> task)
        {
            (T value, Exception? failure) result = await task.ConfigureAwait(false);
            if (result.failure is not null)
            {
                ExceptionDispatchInfo.Capture(result.failure).Throw();
            }
            return result.value;
        }
    }

    private void ReplaceDiagnostics(
        ISet<DiagnosticIdentity> active,
        IEnumerable<Diagnostic> diagnostics
    ) {
        ClearDiagnostics(active);
        foreach (Diagnostic diagnostic in diagnostics)
        {
            m_diagnostics.Publish(diagnostic);
            active.Add(new DiagnosticIdentity(diagnostic.code, diagnostic.semanticID));
        }
    }

    private void ClearDiagnostics(ISet<DiagnosticIdentity> active)
    {
        foreach (DiagnosticIdentity diagnostic in active)
        {
            m_diagnostics.Resolve(diagnostic.code, diagnostic.semanticID);
        }
        active.Clear();
    }

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("A retiring artifact provider cannot accept compilation requests.");
        }
    }

    private static void Retire(
        Task? task,
        CancellationTokenSource? cancellation
    ) {
        if (cancellation is null)
        {
            return;
        }
        cancellation.Cancel();
        if (task is null)
        {
            cancellation.Dispose();
            return;
        }
        _ = task.ContinueWith(
            static (
                completed,
                state
            ) =>
            {
                _ = completed.Exception;
                ((CancellationTokenSource)state!).Dispose();
            },
            cancellation,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

    private readonly record struct ShaderKey(
        Guid shaderID,
        string targetKey,
        string variantKey
    );

    private readonly record struct TextureKey(
        Guid textureID,
        string slotID,
        TextureColorSpace colorSpace
    );

    private readonly record struct DiagnosticIdentity(
        string code,
        string? semanticID
    );

    private sealed class ShaderEntry
    {
        internal string semanticHash { get; set; } = string.Empty;
        internal long extensionGeneration { get; set; } = long.MinValue;
        internal bool latestSucceeded { get; set; }
        internal IReadOnlyList<ShaderDiagnostic> sourceDiagnostics { get; set; } = [];
        internal long attemptedContentVersion { get; set; } = long.MinValue;
        internal RenderShaderArtifact? artifact { get; set; }
        internal RenderTargetArtifactStatus status { get; set; } = RenderTargetArtifactStatus.Unavailable;
        internal Task<ShaderCompilationResult>? pending { get; set; }
        internal CancellationTokenSource? cancellation { get; set; }
        internal HashSet<DiagnosticIdentity> diagnostics { get; } = [];
    }

    private sealed class TextureEntry
    {
        internal long attemptedContentVersion { get; set; } = long.MinValue;
        internal byte[]? artifact { get; set; }
        internal RenderTargetArtifactStatus status { get; set; } = RenderTargetArtifactStatus.Unavailable;
        internal Task<byte[]>? pending { get; set; }
        internal CancellationTokenSource? cancellation { get; set; }
        internal HashSet<DiagnosticIdentity> diagnostics { get; } = [];
    }
}
