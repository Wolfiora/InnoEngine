using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using BGCS.Core.Hosting;
using BGCS.Infrastructure.IO;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Bindings;

// One bounded, replaceable analysis per component, beside the generation lock.
// The record is a hint. The active request and BGCS dependency checks remain authoritative.
internal sealed class BindingAnalysisCache
{
    private readonly AtomicFile m_file = new();
    private readonly PathBoundary m_paths = new();

    internal BindingInputPlanning.PlannedInput? Read(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        string sdk,
        CancellationToken cancellationToken
    ) {
        string path = GetPath(context, definition);
        if (!File.Exists(path))
        {
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        int offset = SHA256.HashSizeInBytes;
        if (bytes.Length <= offset || !SHA256.HashData(bytes.AsSpan(offset)).AsSpan().SequenceEqual(bytes.AsSpan(0, offset)))
        {
            return null;
        }
        BindingInputPlanning.PlannedInput? input;
        try
        {
            input = JsonSerializer.Deserialize<BindingInputPlanning.PlannedInput>(bytes.AsSpan(offset));
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
        if (input is not { analysis.snapshot: not null } || input.sdk != sdk || input.analysis.target is null)
        {
            return null;
        }
        using HostServices services = BindingHostFactory.CreateHostServices(context.engineRoot);
        BindingAnalysis analysis = input.analysis;
        string? mismatch = SourceSnapshotBatch.GetMismatch(
            analysis.argumentInputs is { } arguments ? [analysis.snapshot, arguments] : [analysis.snapshot],
            services.paths,
            cancellationToken
        );
        return mismatch is null ? input : null;
    }

    internal void Publish(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        BindingInputPlanning.PlannedInput input
    ) {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(input);
        byte[] bytes = [..SHA256.HashData(payload), ..payload];
        m_file.WriteAllBytes(GetPath(context, definition), bytes);
    }

    private string GetPath(
        NativeBuildContext context,
        BindingGenerationConfiguration definition
    ) {
        string root = definition.component.GetNativeRoot(context.engineRoot);
        string path = Path.Combine(root, "obj", "bindings", "analysis.v1");
        m_paths.RequireUnlinkedPath(root, path);
        return path;
    }
}
