using System;
using System.IO;
using System.Linq;
using System.Threading;
using BGCS;
using BGCS.Core.Artifacts;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Bindings;

internal sealed class BindingGenerationDiagnostics
{
    private readonly BindingHostExecution m_bindingHostExecution = new();
    private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();

    internal void Generate(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        GenerationRequest request,
        string candidate,
        string nativeOutput,
        string managedOutput,
        CancellationToken cancellationToken
    ) {
        var leases = new FileLeaseSource();
        GenerationRequest selected = request.WithConfiguration(
            request.configuration with
            {
                output = request.configuration.output with { root = candidate }
            }
        );
        context.RecordBindingGeneration();
        string root = Path.Combine(context.engineRoot, "artifacts", "build-tools", "bindings", "sdk-workspaces");
        string workspace = selected.configuration.cache.directory;
        var cache = new BuildCachePublisher(root, BuildCacheArtifactRole.ReusableWorkspace);
        m_buildCacheOwnerCatalog.Register(
            context.engineRoot,
            root,
            "bgcs-workspaces",
            BuildCacheArtifactRole.ReusableWorkspace,
            cancellationToken
        );
        using FileLease activity = cache.AcquireUseAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
        using FileLease ownership = leases.AcquireAsync(workspace + ".lock", Timeout.InfiniteTimeSpan, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        cache.BeginWorkingDirectory(workspace, workspace + ".lock", definition.request.targetID, cancellationToken);
        m_bindingHostExecution.Generate(selected, definition.profile, context.engineRoot, nativeOutput, managedOutput, cancellationToken);
        cache.Record(workspace, workspace + ".lock", [], null, definition.request.targetID, cancellationToken);
    }

    internal void RequireEqual(
        string candidate,
        string current,
        bool normalizeNewlines
    ) {
        string[] files = Directory.EnumerateFiles(candidate, "*", SearchOption.AllDirectories).ToArray();
        if (!Directory.Exists(current) || Directory.EnumerateFiles(current, "*", SearchOption.AllDirectories).Count() != files.Length)
        {
            throw new InvalidDataException($"Generated output is missing or has a different file inventory: {current}");
        }
        foreach (string file in files)
        {
            string other = Path.Combine(current, Path.GetRelativePath(candidate, file));
            bool equal = File.Exists(other)
                         && (
                             normalizeNewlines
                             ? File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal)
                               == File.ReadAllText(other).Replace("\r\n", "\n", StringComparison.Ordinal)
                             : File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(other))
                         );
            if (!equal)
            {
                throw new InvalidDataException($"Generated output is out of date: {other}");
            }
        }
    }
}
