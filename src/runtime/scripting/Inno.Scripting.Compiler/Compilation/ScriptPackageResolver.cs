using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptPackageResolver
{
    private readonly ScriptManagedReferenceReader m_referenceReader = new();

    internal async ValueTask<ScriptSourceSet> ResolveAsync(
        IScriptCompilationEnvironmentProvider environment,
        ScriptSourceSet sources,
        string runtimeIdentifier,
        bool refresh = false,
        CancellationToken cancellationToken = default
    ) {
        var graphs = new Dictionary<string, PackageGraph>(StringComparer.OrdinalIgnoreCase);
        var restoredGraphs = new Dictionary<string, PackageGraph>(StringComparer.OrdinalIgnoreCase);
        var resolved = new List<ScriptAssemblyInput>(sources.assemblies.Count);
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ScriptManagedReference reference in assembly.managedReferences)
            {
                reference.ValidateTarget(assembly.scope, runtimeIdentifier);
            }
            PackageGraph[] upstream = assembly.references.Select(name => graphs[name]).ToArray();
            ScriptPackageReference[] requirements = GetRequirements(assembly, upstream);
            string graphKey = string.Join(';', requirements.Select(static reference => $"{reference.id}@{reference.version}"));
            if (!restoredGraphs.TryGetValue(graphKey, out PackageGraph? graph))
            {
                graph = await RestoreGraphAsync(
                    environment,
                    requirements,
                    runtimeIdentifier,
                    refresh,
                    cancellationToken
                ).ConfigureAwait(false);
                restoredGraphs.Add(graphKey, graph);
            }
            graphs.Add(assembly.name, graph);
            foreach (ScriptManagedReference reference in graph.compile.Concat(graph.runtime.Values))
            {
                reference.ValidateTarget(assembly.scope, runtimeIdentifier);
            }
            foreach (ScriptManagedReference dependency in upstream.SelectMany(static graph => graph.runtime.Values))
            {
                if (!graph.runtime.TryGetValue(dependency.name, out ScriptManagedReference? selected)
                    || dependency.fingerprint != selected.fingerprint
                ) {
                    throw new InvalidDataException(
                        $"Package graph for '{assembly.name}' would replace upstream managed dependency '{dependency.name}'."
                    );
                }
            }
            resolved.Add(
                assembly with
                {
                    packageCompileReferences = graph.compile,
                    packageRuntimeReferences = graph.runtime.Values
                        .Where(reference => !upstream.Any(dependency => dependency.runtime.ContainsKey(reference.name)))
                        .ToArray()
                }
            );
        }
        ScriptSourceSet result = sources with { assemblies = resolved };
        result.ValidateManagedReferenceOwners();
        return result;
    }

    private ScriptPackageReference[] GetRequirements(
        ScriptAssemblyInput assembly,
        IReadOnlyList<PackageGraph> upstream
    ) {
        var requirements = new Dictionary<string, ScriptPackageReference>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptPackageReference reference in assembly.packageReferences.Concat(
            upstream.SelectMany(static graph => graph.requirements)
        )) {
            if (requirements.TryGetValue(reference.id, out ScriptPackageReference? previous)
                && !string.Equals(previous.version, reference.version, StringComparison.OrdinalIgnoreCase)
            ) {
                throw new InvalidDataException(
                    $"Package '{reference.id}' has conflicting versions '{previous.version}' and '{reference.version}' "
                    + $"in the script assembly graph for '{assembly.name}'."
                );
            }
            requirements.TryAdd(reference.id, reference);
        }
        return requirements.Values.OrderBy(static reference => reference.id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async ValueTask<PackageGraph> RestoreGraphAsync(
        IScriptCompilationEnvironmentProvider environment,
        IReadOnlyList<ScriptPackageReference> requirements,
        string runtimeIdentifier,
        bool refresh,
        CancellationToken cancellationToken
    ) {
        var implementations = new Dictionary<string, ScriptManagedReference>(StringComparer.OrdinalIgnoreCase);
        if (requirements.Count == 0)
        {
            return new PackageGraph(requirements, [], implementations);
        }
        ScriptPackageAssets assets = await environment.RestorePackagesAsync(requirements, runtimeIdentifier, refresh, cancellationToken)
            .ConfigureAwait(false);
        foreach (ScriptPackageAsset asset in assets.runtime.OrderBy(static asset => asset.path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScriptManagedReference reference = m_referenceReader.FromPackageAsset(asset);
            if (!implementations.TryAdd(reference.name, reference))
            {
                throw new InvalidDataException($"The SDK package graph selected multiple implementations of '{reference.name}'.");
            }
        }
        var compile = new Dictionary<string, ScriptManagedReference>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptPackageAsset asset in assets.compile.OrderBy(static asset => asset.path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScriptManagedReference reference = m_referenceReader.FromPackageAsset(asset);
            if (!compile.TryAdd(reference.name, reference))
            {
                throw new InvalidDataException($"The SDK package graph selected multiple compile references for '{reference.name}'.");
            }
        }
        return new PackageGraph(requirements, compile.Values.ToArray(), implementations);
    }

    private sealed record PackageGraph(
        IReadOnlyList<ScriptPackageReference> requirements,
        IReadOnlyList<ScriptManagedReference> compile,
        IReadOnlyDictionary<string, ScriptManagedReference> runtime
    );
}
