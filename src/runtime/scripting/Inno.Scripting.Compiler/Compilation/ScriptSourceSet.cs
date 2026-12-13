using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Extensibility.Modules;

namespace Inno.Scripting.Compiler;

internal sealed record ScriptSourceSet(
    IReadOnlyList<string> gameSources,
    IReadOnlyList<string> editorSources,
    IReadOnlyList<ScriptAssemblyDefinition> definitions,
    IReadOnlyList<ScriptAssemblyInput> assemblies,
    bool includesEditor
) {
    internal IEnumerable<ScriptManagedReference> GetCompilationReferences(ScriptAssemblyInput assembly)
        => GetManagedReferences(assembly).Concat(assembly.packageCompileReferences);

    internal IReadOnlyList<ScriptManagedReference> GetManagedReferences(ScriptAssemblyInput assembly)
    {
        Dictionary<string, ScriptAssemblyInput> byName = assemblies.ToDictionary(
            static value => value.name,
            StringComparer.OrdinalIgnoreCase
        );
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, ScriptManagedReference>(StringComparer.OrdinalIgnoreCase);
        Visit(assembly);
        return references.Values.OrderBy(static reference => reference.name, StringComparer.Ordinal).ToArray();

        void Visit(ScriptAssemblyInput input)
        {
            if (!visited.Add(input.name))
            {
                return;
            }
            foreach (ScriptManagedReference reference in input.managedReferences)
            {
                references.TryAdd(reference.name, reference);
            }
            foreach (string dependency in input.references)
            {
                Visit(byName[dependency]);
            }
        }
    }

    internal static void ValidateManagedReferenceOwners(IReadOnlyList<ScriptAssemblyInput> assemblies)
    {
        HashSet<string> scriptNames = assemblies.Select(static assembly => assembly.name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, (AssemblyDomain domain, string owner, string fingerprint)>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptAssemblyInput assembly in assemblies)
        {
            string owner = assembly.domain == AssemblyDomain.InnoPlugin
                           ? assembly.ownerPluginID
                           : assembly.scope.ToString();
            foreach (ScriptManagedReference reference in assembly.managedArtifacts)
            {
                if (scriptNames.Contains(reference.name))
                {
                    throw new InvalidDataException($"Managed reference '{reference.name}' duplicates a script assembly.");
                }
                if (owners.TryGetValue(reference.name, out var previous)
                    && previous != (assembly.domain, owner, reference.fingerprint)
                ) {
                    throw new InvalidDataException(
                        $"Managed reference '{reference.name}' has conflicting files or module owners. "
                        + "Declare it in one module and use script assembly references to share that module's API."
                    );
                }
                owners.TryAdd(reference.name, (assembly.domain, owner, reference.fingerprint));
            }
        }
    }
}

internal sealed record ScriptAssemblyDefinition(
    string name,
    AssetSourceID source,
    string directory,
    ScriptAssemblyScope scope,
    AssemblyDomain domain,
    string ownerPluginID,
    IReadOnlyList<string> references,
    IReadOnlyList<ScriptManagedReference> managedReferences,
    IReadOnlyList<ScriptPackageReference> packageReferences,
    IReadOnlyList<string> defines,
    bool nullable,
    bool allowUnsafe,
    string configurationHash
) {
    /// <summary>
    /// Gets whether the assembly includes an Editor presentation.
    /// </summary>
    public bool editorPresentation { get; init; }
}

internal sealed record ScriptAssemblyInput(
    string name,
    ScriptAssemblyScope scope,
    AssemblyDomain domain,
    string ownerPluginID,
    IReadOnlyList<ScriptSourceInput> sources,
    IReadOnlyList<string> references,
    IReadOnlyList<ScriptManagedReference> managedReferences,
    IReadOnlyList<ScriptPackageReference> packageReferences,
    IReadOnlyList<string> defines,
    bool nullable,
    bool allowUnsafe,
    string definitionHash
) {
    /// <summary>
    /// Gets whether the assembly includes an Editor presentation.
    /// </summary>
    public bool editorPresentation { get; init; }

    /// <summary>
    /// Gets the source mount path for the presentation.
    /// </summary>
    public string presentationRoot { get; init; } = string.Empty;

    /// <summary>
    /// Gets the captured presentation source text.
    /// </summary>
    public IReadOnlyList<ScriptSourceInput> presentationSources { get; init; } = [];

    /// <summary>
    /// Gets the ordered compilation images selected by Build.
    /// </summary>
    public IReadOnlyList<ScriptManagedReference> packageCompileReferences { get; init; } = [];

    /// <summary>
    /// Gets the additional runtime package assets owned by this assembly.
    /// </summary>
    public IReadOnlyList<ScriptManagedReference> packageRuntimeReferences { get; init; } = [];

    internal IEnumerable<ScriptManagedReference> managedArtifacts => managedReferences.Concat(packageRuntimeReferences);
}

internal sealed record ScriptSourceInput(
    AssetPath assetPath,
    string sourcePath,
    string snapshotSource,
    Guid persistentID,
    string contentHash
) {
    internal string relativePath => assetPath.ToString();
}
