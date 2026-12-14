using System;
using System.Collections.Frozen;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptCompilerSession(ScriptCompilerOptions options) : IDisposable
{
    private readonly ScriptRoleClient m_client = new(
        ScriptWorkerRole.Compiler,
        options.projectRootDirectory,
        Guid.NewGuid(),
        options.workerEntryAssembly
    );

    private readonly CancellationTokenSource m_lifetime = new();
    private Task? m_warmup;
    private long m_revision;
    private int m_disposed;

    /// <summary>
    /// Cancels prewarming and retires the owned Compiler process.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref m_disposed, 1) != 0)
        {
            return;
        }
        m_lifetime.Cancel();
        m_client.Dispose();
        m_lifetime.Dispose();
    }

    internal int? processID => m_client.processID;

    internal IDisposable? RetainForSdkAdmission()
        => JobResourceManager.instance.processCapacity > 1
           ? m_client.RetainForProcessAdmission()
           : null;

    internal void Prewarm()
    {
        if (JobResourceManager.instance.processCapacity == 1)
        {
            return;
        }
        CancellationToken token = m_lifetime.Token;
        m_warmup ??= JobResourceManager.instance.RunIOAsync(async () =>
        {
            using IDisposable? workers = options.retainWorkersForSdkAdmission?.Invoke();
            ScriptCompilationManifest manifest = await new ScriptManifestCapture(options)
                .CaptureAsync(new ScriptSourceSet([], [], [], [], true), null, token)
                .ConfigureAwait(false);
            await PrepareAsync(ScriptCompilerOperation.Prewarm, manifest, token).ConfigureAwait(false);
        }, token);
    }

    internal async Task<ScriptCompilationResult> CompileAsync(
        ScriptCompilationManifest manifest,
        TimeSpan capture,
        CancellationToken cancellationToken
    ) {
        await AwaitStartupAsync(cancellationToken).ConfigureAwait(false);
        byte[] response = await SendAsync(
            new ScriptCompilerRequest(ScriptCompilerOperation.Compile, manifest, capture),
            cancellationToken
        ).ConfigureAwait(false);
        ScriptCompilerReply reply = JsonSerializer.Deserialize(response, ScriptCompilerJsonContext.Default.ScriptCompilerReply)
                                    ?? throw new InvalidDataException("Missing compiler result.");
        return new ScriptCompilationResult(
            reply.success,
            reply.diagnostics,
            reply.outputDirectory,
            reply.modules,
            reply.compiled,
            reply.reused,
            reply.timings
        )
        {
            artifactFingerprints = reply.fingerprints.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            owner = options,
            manifest = manifest
        };
    }

    internal async Task ProjectAsync(
        ScriptCompilationManifest manifest,
        CancellationToken cancellationToken
    ) {
        await AwaitStartupAsync(cancellationToken).ConfigureAwait(false);
        await PrepareAsync(ScriptCompilerOperation.Project, manifest, cancellationToken).ConfigureAwait(false);
    }

    private async Task PrepareAsync(
        ScriptCompilerOperation operation,
        ScriptCompilationManifest manifest,
        CancellationToken cancellationToken
    ) {
        byte[] response = await SendAsync(new ScriptCompilerRequest(operation, manifest, default), cancellationToken)
            .ConfigureAwait(false);
        if (response.Length > 0)
        {
            ScriptCompilerReply? reply = JsonSerializer.Deserialize(response, ScriptCompilerJsonContext.Default.ScriptCompilerReply);
            string message = reply?.diagnostics is { Count: > 0 } diagnostics
                             ? diagnostics[0].message
                             : $"The worker rejected the {operation} request.";
            throw new InvalidDataException(message);
        }
    }

    private async Task AwaitStartupAsync(CancellationToken cancellationToken)
    {
        if (m_warmup is { } startup)
        {
            try
            {
                await startup.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (startup.IsFaulted && !cancellationToken.IsCancellationRequested)
            {
                // Retry with the actual selection. A failed speculative request has no publication rights.
            }
        }
    }

    private async Task<byte[]> SendAsync(
        ScriptCompilerRequest request,
        CancellationToken cancellationToken
    ) {
        try
        {
            return await m_client.RequestAsync(
                Interlocked.Increment(ref m_revision),
                JsonSerializer.SerializeToUtf8Bytes(request, ScriptCompilerJsonContext.Default.ScriptCompilerRequest),
                cancellationToken
            ).ConfigureAwait(false);
        }
        finally
        {
            if (JobResourceManager.instance.processCapacity == 1)
            {
                await m_client.RetireWhenIdleAsync().ConfigureAwait(false);
            }
        }
    }
}
