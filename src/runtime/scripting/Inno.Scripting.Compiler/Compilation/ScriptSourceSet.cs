using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Extensibility.Modules;
using Inno.Plugins.Authoring;

namespace Inno.Scripting.Compiler;

internal sealed record ScriptSourceSet(
    IReadOnlyList<string> gameSources,
    IReadOnlyList<string> editorSources,
    IReadOnlyList<ScriptAssemblyDefinition> definitions,
    IReadOnlyList<ScriptAssemblyInput> assemblies,
    bool includesEditor
) {
    private const string C_GAME_ASSEMBLY_NAME = "Inno.GameScripts";
    private const string C_EDITOR_ASSEMBLY_NAME = "Inno.EditorScripts";
    private const string C_TEST_ASSEMBLY_NAME = "Inno.TestScripts";
    private const string C_TEST_SUFFIX = ".test.cs";

    internal static ScriptSourceSet Discover(
        AssetPipeline assets,
        PluginEnvironment plugins,
        bool includeEditor,
        IAssetSourceSnapshot? sourceSnapshot = null
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(plugins);
        if (!assets.isInitialized)
        {
            throw new InvalidOperationException("Script discovery requires the Asset Database.");
        }

        IAssetSourceSnapshot? candidateAssets = sourceSnapshot ?? plugins.compilationAssets;
        AssetFileEntry[] entries = (candidateAssets?.GetFileSystemEntries(includeDirectories: false)
                                    ?? assets.GetFileSystemEntries(includeDirectories: false))
            .Where(entry => includeEditor || !entry.isSampleContent)
            .Where(entry => includeEditor || !AssetSample.IsRuntimeExcluded(entry.assetPath, isDirectory: false))
            .OrderBy(static entry => entry.assetPath.source.value, StringComparer.Ordinal)
            .ThenBy(static entry => entry.assetPath.localPath, StringComparer.Ordinal)
            .ToArray();
        ScriptAssemblyDefinition[] explicitDefinitions = entries
            .Where(static entry => (
                !entry.isSampleContent
                && string.Equals(entry.extension, ".iasmdef", StringComparison.OrdinalIgnoreCase)
            ))
            .Select(entry => ParseDefinition(entry, candidateAssets, assets))
            .OrderBy(static definition => definition.source.value, StringComparer.Ordinal)
            .ThenBy(static definition => definition.directory, StringComparer.Ordinal)
            .ToArray();

        var builders = new Dictionary<string, AssemblyBuilder>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptAssemblyDefinition definition in explicitDefinitions)
        {
            AddBuilder(builders, definition);
        }
        if (builders.ContainsKey(C_GAME_ASSEMBLY_NAME) || builders.ContainsKey(C_EDITOR_ASSEMBLY_NAME)
            || builders.ContainsKey(C_TEST_ASSEMBLY_NAME)
        ) {
            throw new InvalidDataException(
                $"Assembly definitions cannot use the reserved {C_GAME_ASSEMBLY_NAME}, {C_EDITOR_ASSEMBLY_NAME} or {C_TEST_ASSEMBLY_NAME} names."
            );
        }

        PluginCandidate[] codePlugins = plugins.compilationPlugins
            .Where(candidate => entries.Any(entry => (
                entry.assetPath.source == candidate.sourceMount.id
                && string.Equals(entry.extension, ".cs", StringComparison.OrdinalIgnoreCase)
            )))
            .ToArray();
        ValidateManifestDefinitions(entries, explicitDefinitions, codePlugins);

        var pluginDefaultNames = new Dictionary<string, PluginDefaultNames>(StringComparer.Ordinal);
        foreach (PluginCandidate plugin in codePlugins)
        {
            string runtimeName = CreatePluginAssemblyName(plugin.manifest.pluginId);
            string editorName = runtimeName + ".Editor";
            string samplesName = runtimeName + ".Samples";
            string testsName = runtimeName + ".Tests";
            pluginDefaultNames.Add(
                plugin.manifest.pluginId,
                new PluginDefaultNames(runtimeName, editorName, samplesName, testsName)
            );
            AddBuilder(
                builders,
                CreateDefaultDefinition(
                    runtimeName,
                    plugin.sourceMount.id,
                    ScriptAssemblyScope.Runtime,
                    AssemblyDomain.InnoPlugin,
                    plugin.manifest.pluginId,
                    "plugin-default-runtime"
                )
            );
            AddBuilder(
                builders,
                CreateDefaultDefinition(
                    editorName,
                    plugin.sourceMount.id,
                    ScriptAssemblyScope.Editor,
                    AssemblyDomain.InnoPlugin,
                    plugin.manifest.pluginId,
                    "plugin-default-editor"
                )
            );
            if (includeEditor)
            {
                AddBuilder(
                    builders,
                    CreateDefaultDefinition(
                        samplesName,
                        plugin.sourceMount.id,
                        ScriptAssemblyScope.Editor,
                        AssemblyDomain.InnoPlugin,
                        plugin.manifest.pluginId,
                        "plugin-authoring-samples"
                    )
                );
                AddBuilder(
                    builders,
                    CreateDefaultDefinition(
                        testsName,
                        plugin.sourceMount.id,
                        ScriptAssemblyScope.Editor,
                        AssemblyDomain.InnoPlugin,
                        plugin.manifest.pluginId,
                        "plugin-default-tests"
                    )
                );
            }
        }

        AddBuilder(
            builders,
            CreateDefaultDefinition(
                C_GAME_ASSEMBLY_NAME,
                AssetSourceID.project,
                ScriptAssemblyScope.Runtime,
                AssemblyDomain.InnoScripting,
                string.Empty,
                "project-default-runtime"
            )
        );
        AddBuilder(
            builders,
            CreateDefaultDefinition(
                C_EDITOR_ASSEMBLY_NAME,
                AssetSourceID.project,
                ScriptAssemblyScope.Editor,
                AssemblyDomain.InnoScripting,
                string.Empty,
                "project-default-editor"
            )
        );
        AddBuilder(
            builders,
            CreateDefaultDefinition(
                C_TEST_ASSEMBLY_NAME,
                AssetSourceID.project,
                ScriptAssemblyScope.Editor,
                AssemblyDomain.InnoScripting,
                string.Empty,
                "project-default-tests"
            )
        );

        ConfigureDefaultReferences(builders, explicitDefinitions, codePlugins, pluginDefaultNames);
        foreach (AssetFileEntry entry in entries.Where(static entry =>
                     string.Equals(entry.extension, ".cs", StringComparison.OrdinalIgnoreCase))
        ) {
            if (entry.isSampleContent)
            {
                if (entry.assetPath.source == AssetSourceID.project)
                {
                    continue;
                }
                if (!plugins.TryGetCompilationPlugin(entry.assetPath.source, out PluginCandidate? samplePlugin)
                    || samplePlugin is null
                    || !pluginDefaultNames.TryGetValue(
                        samplePlugin.manifest.pluginId,
                        out PluginDefaultNames sampleNames
                    )
                ) {
                    throw new InvalidDataException($"Sample script '{entry.assetPath}' has no active Plugin.");
                }
                builders[sampleNames.samples].sources.Add(CreateSourceInput(entry, candidateAssets, assets));
                continue;
            }
            ScriptAssemblyDefinition? definition = FindNearestDefinition(entry.assetPath, explicitDefinitions);
            bool test = entry.assetPath.localPath.EndsWith(C_TEST_SUFFIX, StringComparison.OrdinalIgnoreCase);
            if (test && definition is null && !includeEditor)
            {
                continue;
            }
            ScriptAssemblyScope scope = definition?.scope
                                        ?? (test || entry.assetPath.localPath.EndsWith(".editor.cs", StringComparison.OrdinalIgnoreCase)
                                            ? ScriptAssemblyScope.Editor
                                            : ScriptAssemblyScope.Runtime);
            AssemblyBuilder builder;
            if (definition is not null)
            {
                builder = builders[definition.name];
            }
            else if (entry.assetPath.source == AssetSourceID.project)
            {
                builder = builders[test
                                   ? C_TEST_ASSEMBLY_NAME
                                   : scope == ScriptAssemblyScope.Editor
                                     ? C_EDITOR_ASSEMBLY_NAME
                                     : C_GAME_ASSEMBLY_NAME];
            }
            else
            {
                if (!plugins.TryGetCompilationPlugin(entry.assetPath.source, out PluginCandidate? plugin)
                    || plugin is null
                    || !pluginDefaultNames.TryGetValue(plugin.manifest.pluginId, out PluginDefaultNames names)
                ) {
                    throw new InvalidDataException(
                        $"Script '{entry.assetPath}' does not belong to an active Plugin source."
                    );
                }
                builder = builders[test ? names.tests : scope == ScriptAssemblyScope.Editor ? names.editor : names.runtime];
            }
            builder.sources.Add(CreateSourceInput(entry, candidateAssets, assets));
        }

        IReadOnlyDictionary<string, AssemblyBuilder> compilationBuilders = includeEditor
            ? builders
            : builders
                .Where(static pair => pair.Value.definition.scope == ScriptAssemblyScope.Runtime)
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        ScriptAssemblyInput[] assemblies = ValidateAndOrderAssemblies(compilationBuilders, plugins);
        return new ScriptSourceSet(
            builders[C_GAME_ASSEMBLY_NAME].sources.Select(static source => source.sourcePath).ToArray(),
            includeEditor
            ? builders[C_EDITOR_ASSEMBLY_NAME].sources.Select(static source => source.sourcePath).ToArray()
            : [],
            includeEditor
            ? explicitDefinitions
            : explicitDefinitions.Where(static definition => (
                definition.scope == ScriptAssemblyScope.Runtime
            )).ToArray(),
            assemblies,
            includeEditor
        );
    }

    private static ScriptAssemblyDefinition ParseDefinition(
        AssetFileEntry entry,
        IAssetSourceSnapshot? candidateAssets,
        AssetPipeline assets
    ) {
        ScriptAssemblyDefinitionAsset asset = candidateAssets is null
                                              ? assets.Load<ScriptAssemblyDefinitionAsset>(entry.assetPath)
                                              : candidateAssets.Load<ScriptAssemblyDefinitionAsset>(entry.assetPath);
        bool hasInfo = candidateAssets is null
                       ? assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
                       : candidateAssets.TryGetInfo(entry.assetPath, out info);
        if (!hasInfo || info is null)
        {
            throw new InvalidDataException($"Script assembly definition '{entry.assetPath}' has no metadata.");
        }
        bool isPlugin = entry.assetPath.source != AssetSourceID.project;
        return new ScriptAssemblyDefinition(
            asset.assemblyName,
            entry.assetPath.source,
            Path.GetDirectoryName(entry.assetPath.localPath)?.Replace('\\', '/') ?? string.Empty,
            asset.scope,
            isPlugin ? AssemblyDomain.InnoPlugin : AssemblyDomain.InnoScripting,
            isPlugin ? entry.assetPath.source.value : string.Empty,
            asset.references,
            asset.defines,
            asset.nullable,
            asset.allowUnsafe,
            ComputeDefinitionHash(asset)
        );
    }

    private static ScriptSourceInput CreateSourceInput(
        AssetFileEntry entry,
        IAssetSourceSnapshot? candidateAssets,
        AssetPipeline assets
    ) {
        bool hasInfo = candidateAssets is null
                       ? assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
                       : candidateAssets.TryGetInfo(entry.assetPath, out info);
        if (!hasInfo
            || info is null
            || info.persistentID == Guid.Empty
            || !(candidateAssets is null
                 ? assets.TryGetArtifact(info.persistentID, "source", out AssetArtifactInfo? source)
                 : candidateAssets.TryGetArtifact(info.persistentID, "source", out source))
            || source is null
        ) {
            throw new InvalidDataException($"Script source '{entry.assetPath}' has no committed source artifact.");
        }
        IReadOnlyList<AssetSourceMount> mounts = candidateAssets?.sourceMounts ?? assets.sourceMounts;
        AssetSourceMount mount = mounts.Single(candidate => candidate.id == entry.assetPath.source);
        using ArtifactLease lease = candidateAssets is null
                                    ? assets.AcquireArtifact(info.persistentID, "source")
                                    : candidateAssets.AcquireArtifact(info.persistentID, "source");
        using var reader = new StreamReader(lease.OpenRead(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return new ScriptSourceInput(
            entry.assetPath,
            mount.Resolve(entry.assetPath.localPath),
            reader.ReadToEnd(),
            info.persistentID,
            source.contentHash
        );
    }

    private static string ComputeDefinitionHash(ScriptAssemblyDefinitionAsset asset)
    {
        string normalized = string.Join(
            '\n',
            new[]
            {
                asset.assemblyName,
                asset.scope.ToString(),
                asset.nullable.ToString(),
                asset.allowUnsafe.ToString()
            }
                .Concat(asset.references.OrderBy(static value => value, StringComparer.Ordinal))
                .Concat(asset.defines.OrderBy(static value => value, StringComparer.Ordinal))
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static void ValidateManifestDefinitions(
        IReadOnlyList<AssetFileEntry> entries,
        IReadOnlyList<ScriptAssemblyDefinition> definitions,
        IReadOnlyList<PluginCandidate> plugins
    ) {
        _ = definitions;
        foreach (PluginCandidate plugin in plugins)
        {
            string[] declared = plugin.manifest.assemblyDefinitions
                .Select(static path => (
                    path.StartsWith("Assets/", StringComparison.Ordinal)
                    ? path["Assets/".Length..]
                    : path
                ))
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray();
            string[] discovered = entries
                .Where(entry => (
                    entry.assetPath.source == plugin.sourceMount.id
                    && !entry.isSampleContent
                    && string.Equals(entry.extension, ".iasmdef", StringComparison.OrdinalIgnoreCase)
                ))
                .Select(static entry => entry.assetPath.localPath)
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray();
            if (!declared.SequenceEqual(discovered, StringComparer.Ordinal))
            {
                throw new InvalidDataException(
                    $"Plugin '{plugin.manifest.pluginId}' assemblyDefinitions do not match its imported .iasmdef sources."
                );
            }
        }
    }

    private static void ConfigureDefaultReferences(
        IReadOnlyDictionary<string, AssemblyBuilder> builders,
        IReadOnlyList<ScriptAssemblyDefinition> explicitDefinitions,
        IReadOnlyList<PluginCandidate> plugins,
        IReadOnlyDictionary<string, PluginDefaultNames> defaultNames
    ) {
        AssemblyBuilder game = builders[C_GAME_ASSEMBLY_NAME];
        AssemblyBuilder editor = builders[C_EDITOR_ASSEMBLY_NAME];
        AssemblyBuilder tests = builders[C_TEST_ASSEMBLY_NAME];
        foreach (PluginCandidate plugin in plugins)
        {
            PluginDefaultNames names = defaultNames[plugin.manifest.pluginId];
            AssemblyBuilder runtime = builders[names.runtime];
            AssemblyBuilder pluginEditor = builders[names.editor];
            AssemblyBuilder? samples = builders.GetValueOrDefault(names.samples);
            AssemblyBuilder? pluginTests = builders.GetValueOrDefault(names.tests);
            pluginEditor.references.Add(names.runtime);
            if (samples is not null)
            {
                samples.references.Add(names.runtime);
                samples.references.Add(names.editor);
            }
            pluginTests?.references.Add(names.runtime);
            pluginTests?.references.Add(names.editor);
            foreach (string dependencyID in plugin.manifest.dependencies)
            {
                foreach (ScriptAssemblyDefinition dependency in explicitDefinitions.Where(definition => (
                    definition.ownerPluginID == dependencyID
                ))
                ) {
                    if (dependency.scope == ScriptAssemblyScope.Runtime)
                    {
                        runtime.references.Add(dependency.name);
                    }
                    pluginEditor.references.Add(dependency.name);
                    samples?.references.Add(dependency.name);
                    pluginTests?.references.Add(dependency.name);
                }
                if (defaultNames.TryGetValue(dependencyID, out PluginDefaultNames dependencyDefaults))
                {
                    runtime.references.Add(dependencyDefaults.runtime);
                    pluginEditor.references.Add(dependencyDefaults.runtime);
                    pluginEditor.references.Add(dependencyDefaults.editor);
                    samples?.references.Add(dependencyDefaults.runtime);
                    samples?.references.Add(dependencyDefaults.editor);
                    pluginTests?.references.Add(dependencyDefaults.runtime);
                    pluginTests?.references.Add(dependencyDefaults.editor);
                }
            }
            game.references.Add(names.runtime);
            editor.references.Add(names.runtime);
            editor.references.Add(names.editor);
            tests.references.Add(names.runtime);
            tests.references.Add(names.editor);
            foreach (ScriptAssemblyDefinition definition in explicitDefinitions.Where(candidate => (
                candidate.ownerPluginID == plugin.manifest.pluginId
            ))
            ) {
                if (definition.scope == ScriptAssemblyScope.Runtime)
                {
                    game.references.Add(definition.name);
                }
                editor.references.Add(definition.name);
                tests.references.Add(definition.name);
            }
        }
        editor.references.Add(C_GAME_ASSEMBLY_NAME);
        tests.references.Add(C_GAME_ASSEMBLY_NAME);
        tests.references.Add(C_EDITOR_ASSEMBLY_NAME);
    }

    private static ScriptAssemblyDefinition? FindNearestDefinition(
        AssetPath path,
        IReadOnlyList<ScriptAssemblyDefinition> definitions
    ) {
        string directory = Path.GetDirectoryName(path.localPath)?.Replace('\\', '/') ?? string.Empty;
        return definitions
            .Where(definition => definition.source == path.source && IsWithin(directory, definition.directory))
            .OrderByDescending(static definition => definition.directory.Length)
            .FirstOrDefault();
    }

    private static ScriptAssemblyInput[] ValidateAndOrderAssemblies(
        IReadOnlyDictionary<string, AssemblyBuilder> builders,
        PluginEnvironment plugins
    ) {
        var referencesByAssembly = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (AssemblyBuilder builder in builders.Values)
        {
            string[] references = builder.references
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static value => value, StringComparer.Ordinal)
                .ToArray();
            referencesByAssembly.Add(builder.definition.name, references);
            foreach (string reference in references)
            {
                if (!builders.TryGetValue(reference, out AssemblyBuilder? dependency))
                {
                    throw new InvalidDataException(
                        $"Script assembly '{builder.definition.name}' references unknown assembly '{reference}'."
                    );
                }
                if (builder.definition.scope == ScriptAssemblyScope.Runtime
                    && dependency.definition.scope == ScriptAssemblyScope.Editor
                ) {
                    throw new InvalidDataException(
                        $"Runtime script assembly '{builder.definition.name}' cannot reference editor assembly '{reference}'."
                    );
                }
                ValidateDomainDependency(builder.definition, dependency.definition, plugins);
            }
        }

        var graph = new DependencyGraph<string>(StringComparer.OrdinalIgnoreCase, StringComparer.Ordinal);
        foreach (string name in builders.Keys)
        {
            graph.AddNode(name);
        }
        foreach ((string name, string[] references) in referencesByAssembly)
        {
            foreach (string reference in references)
            {
                graph.AddDependency(name, reference);
            }
        }
        IReadOnlyList<string> order;
        try
        {
            order = graph.TopologicalSort();
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
        return order.Select(name =>
        {
            AssemblyBuilder builder = builders[name];
            return new ScriptAssemblyInput(
                builder.definition.name,
                builder.definition.scope,
                builder.definition.domain,
                builder.definition.ownerPluginID,
                builder.sources.OrderBy(static value => value.assetPath.ToString(), StringComparer.Ordinal).ToArray(),
                referencesByAssembly[name],
                builder.definition.defines,
                builder.definition.nullable,
                builder.definition.allowUnsafe,
                builder.definition.configurationHash
            );
        }).ToArray();
    }

    private static void ValidateDomainDependency(
        ScriptAssemblyDefinition assembly,
        ScriptAssemblyDefinition dependency,
        PluginEnvironment plugins
    ) {
        if (assembly.domain != AssemblyDomain.InnoPlugin)
        {
            return;
        }
        if (dependency.domain != AssemblyDomain.InnoPlugin)
        {
            throw new InvalidDataException(
                $"Plugin assembly '{assembly.name}' cannot reference project assembly '{dependency.name}'."
            );
        }
        if (string.Equals(assembly.ownerPluginID, dependency.ownerPluginID, StringComparison.Ordinal))
        {
            return;
        }
        if (!plugins.TryGetCompilationPlugin(new AssetSourceID(assembly.ownerPluginID), out PluginCandidate? owner)
            || owner is null
            || !owner.manifest.dependencies.Contains(dependency.ownerPluginID, StringComparer.Ordinal)
        ) {
            throw new InvalidDataException(
                $"Plugin '{assembly.ownerPluginID}' must declare dependency '{dependency.ownerPluginID}' "
                + $"before assembly '{assembly.name}' can reference '{dependency.name}'."
            );
        }
    }

    private static ScriptAssemblyDefinition CreateDefaultDefinition(
        string name,
        AssetSourceID source,
        ScriptAssemblyScope scope,
        AssemblyDomain domain,
        string ownerPluginID,
        string configurationHash
    ) => new(
        name,
        source,
        string.Empty,
        scope,
        domain,
        ownerPluginID,
        [],
        ["DEBUG", "TRACE"],
        nullable: true,
        allowUnsafe: false,
        configurationHash
    );

    private static void AddBuilder(
        IDictionary<string, AssemblyBuilder> builders,
        ScriptAssemblyDefinition definition
    ) {
        if (!builders.TryAdd(definition.name, new AssemblyBuilder(definition)))
        {
            throw new InvalidDataException($"Script assembly name '{definition.name}' is declared more than once.");
        }
    }

    private static string CreatePluginAssemblyName(string pluginID)
    {
        var builder = new StringBuilder("Inno.Plugin.");
        foreach (string segment in pluginID.Split(['.', '-', '_'], StringSplitOptions.RemoveEmptyEntries))
        {
            builder.Append(char.ToUpperInvariant(segment[0]));
            for (int i = 1; i < segment.Length; i++)
            {
                char character = segment[i];
                if (!char.IsLetterOrDigit(character))
                {
                    builder.Append('_');
                    continue;
                }
                builder.Append(char.IsDigit(segment[i - 1]) ? char.ToUpperInvariant(character) : character);
            }
        }
        return builder.ToString();
    }

    private static bool IsWithin(
        string directory,
        string ancestor
    ) => string.IsNullOrEmpty(ancestor)
         || string.Equals(directory, ancestor, StringComparison.OrdinalIgnoreCase)
         || directory.StartsWith(ancestor + "/", StringComparison.OrdinalIgnoreCase);

    private sealed class AssemblyBuilder
    {
        internal AssemblyBuilder(ScriptAssemblyDefinition definition)
        {
            this.definition = definition;
            references.AddRange(definition.references);
        }

        internal ScriptAssemblyDefinition definition { get; }
        internal List<ScriptSourceInput> sources { get; } = [];
        internal List<string> references { get; } = [];
    }

    private readonly record struct PluginDefaultNames(
        string runtime,
        string editor,
        string samples,
        string tests
    );
}

internal sealed record ScriptAssemblyDefinition(
    string name,
    AssetSourceID source,
    string directory,
    ScriptAssemblyScope scope,
    AssemblyDomain domain,
    string ownerPluginID,
    IReadOnlyList<string> references,
    IReadOnlyList<string> defines,
    bool nullable,
    bool allowUnsafe,
    string configurationHash
);

internal sealed record ScriptAssemblyInput(
    string name,
    ScriptAssemblyScope scope,
    AssemblyDomain domain,
    string ownerPluginID,
    IReadOnlyList<ScriptSourceInput> sources,
    IReadOnlyList<string> references,
    IReadOnlyList<string> defines,
    bool nullable,
    bool allowUnsafe,
    string definitionHash
);

internal sealed record ScriptSourceInput(
    AssetPath assetPath,
    string sourcePath,
    string snapshotSource,
    Guid persistentID,
    string contentHash
) {
    internal string relativePath => assetPath.ToString();
}
