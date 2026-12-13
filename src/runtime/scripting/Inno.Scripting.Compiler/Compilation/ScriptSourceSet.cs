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
    private const string GAME_ASSEMBLY_NAME = "Inno.GameScripts";
    private const string EDITOR_ASSEMBLY_NAME = "Inno.EditorScripts";
    private const string TEST_ASSEMBLY_NAME = "Inno.TestScripts";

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

    internal static ScriptSourceSet Discover(
        AssetPipeline assets,
        PluginEnvironment plugins,
        bool includeEditor,
        IAssetSourceSnapshot? sourceSnapshot = null,
        IScriptPresentationCompiler? presentationCompiler = null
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
            .Select(entry => ParseDefinition(entry, candidateAssets, assets, includeEditor))
            .OrderBy(static definition => definition.source.value, StringComparer.Ordinal)
            .ThenBy(static definition => definition.directory, StringComparer.Ordinal)
            .ToArray();

        ScriptAssemblyDefinition[] activeDefinitions = includeEditor && presentationCompiler is not null
            ? explicitDefinitions
            : explicitDefinitions.Where(static definition => !definition.editorPresentation).ToArray();
        var builders = new Dictionary<string, AssemblyBuilder>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptAssemblyDefinition definition in activeDefinitions)
        {
            AddBuilder(builders, definition);
        }
        if (builders.ContainsKey(GAME_ASSEMBLY_NAME) || builders.ContainsKey(EDITOR_ASSEMBLY_NAME)
            || builders.ContainsKey(TEST_ASSEMBLY_NAME)
        ) {
            throw new InvalidDataException(
                $"Assembly definitions cannot use the reserved {GAME_ASSEMBLY_NAME}, {EDITOR_ASSEMBLY_NAME} or {TEST_ASSEMBLY_NAME} names."
            );
        }

        PluginCandidate[] codePlugins = plugins.compilationPlugins
            .Where(candidate => entries.Any(entry => (
                entry.assetPath.source == candidate.sourceMount.id
                && (string.Equals(entry.extension, ".cs", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.extension, ".iasmdef", StringComparison.OrdinalIgnoreCase))
            )))
            .ToArray();
        ValidateManifestDefinitions(entries, explicitDefinitions, plugins.compilationPlugins, includeEditor);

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
                        ScriptAssemblyScope.Tests,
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
                GAME_ASSEMBLY_NAME,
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
                EDITOR_ASSEMBLY_NAME,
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
                TEST_ASSEMBLY_NAME,
                AssetSourceID.project,
                ScriptAssemblyScope.Tests,
                AssemblyDomain.InnoScripting,
                string.Empty,
                "project-default-tests"
            )
        );

        ConfigureDefaultReferences(
            builders,
            activeDefinitions.Where(static definition => !definition.editorPresentation).ToArray(),
            codePlugins,
            pluginDefaultNames
        );
        if (includeEditor && presentationCompiler is not null)
        {
            HashSet<string> extensions = presentationCompiler.sourceExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (AssetFileEntry entry in entries.Where(entry => !entry.isSampleContent && extensions.Contains(entry.extension)))
            {
                if (FindNearestDefinition(entry.assetPath, explicitDefinitions) is { editorPresentation: true } definition)
                {
                    builders[definition.name].presentationSources.Add(CreateSourceInput(entry, candidateAssets, assets));
                }
            }
        }
        foreach (AssetFileEntry entry in entries.Where(static entry =>
                     string.Equals(entry.extension, ".cs", StringComparison.OrdinalIgnoreCase))
        ) {
            ScriptAssemblyScope fileScope = ScriptSourceScope.ReadPath(entry.assetPath);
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
                string assembly = fileScope == ScriptAssemblyScope.Tests ? sampleNames.tests : sampleNames.samples;
                builders[assembly].sources.Add(CreateSourceInput(entry, candidateAssets, assets));
                continue;
            }
            ScriptAssemblyDefinition? definition = FindNearestDefinition(entry.assetPath, explicitDefinitions);
            if (definition is not null && fileScope > definition.scope)
            {
                definition = null;
            }
            ScriptAssemblyScope scope = definition?.scope ?? fileScope;
            if (!includeEditor && scope != ScriptAssemblyScope.Runtime)
            {
                continue;
            }
            if (definition is { editorPresentation: true } && (!includeEditor || presentationCompiler is null))
            {
                continue;
            }
            AssemblyBuilder builder;
            if (definition is not null)
            {
                builder = builders[definition.name];
            }
            else if (entry.assetPath.source == AssetSourceID.project)
            {
                builder = builders[scope switch
                {
                    ScriptAssemblyScope.Tests => TEST_ASSEMBLY_NAME,
                    ScriptAssemblyScope.Editor => EDITOR_ASSEMBLY_NAME,
                    _ => GAME_ASSEMBLY_NAME
                }];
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
                builder = builders[scope switch
                {
                    ScriptAssemblyScope.Tests => names.tests,
                    ScriptAssemblyScope.Editor => names.editor,
                    _ => names.runtime
                }];
            }
            builder.sources.Add(CreateSourceInput(entry, candidateAssets, assets));
        }

        IReadOnlyDictionary<string, AssemblyBuilder> compilationBuilders = includeEditor
            ? builders
            : builders
                .Where(static pair => pair.Value.definition.scope == ScriptAssemblyScope.Runtime)
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        ScriptAssemblyInput[] assemblies = ValidateAndOrderAssemblies(compilationBuilders, plugins);
        ValidateManagedReferenceOwners(assemblies);
        return new ScriptSourceSet(
            builders[GAME_ASSEMBLY_NAME].sources.Select(static source => source.sourcePath).ToArray(),
            includeEditor
            ? builders[EDITOR_ASSEMBLY_NAME].sources.Select(static source => source.sourcePath).ToArray()
            : [],
            includeEditor
            ? activeDefinitions
            : activeDefinitions.Where(static definition => definition.scope == ScriptAssemblyScope.Runtime).ToArray(),
            assemblies,
            includeEditor
        );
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

    private static ScriptAssemblyDefinition ParseDefinition(
        AssetFileEntry entry,
        IAssetSourceSnapshot? candidateAssets,
        AssetPipeline assets,
        bool includeEditor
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
        string directory = Path.GetDirectoryName(entry.assetPath.localPath)?.Replace('\\', '/') ?? string.Empty;
        ScriptManagedReference[] managedReferences = [];
        if ((includeEditor || asset.scope == ScriptAssemblyScope.Runtime) && asset.managedReferences.Length > 0)
        {
            AssetSourceMount mount = (candidateAssets?.sourceMounts ?? assets.sourceMounts)
                .Single(candidate => candidate.id == entry.assetPath.source);
            managedReferences = asset.managedReferences.Order(StringComparer.Ordinal).Select(reference =>
            {
                string localPath = directory.Length == 0 ? reference : directory + "/" + reference;
                if (asset.scope == ScriptAssemblyScope.Runtime
                    && AssetSample.IsRuntimeExcluded(new AssetPath(mount.id, localPath), isDirectory: false)
                ) {
                    throw new InvalidDataException($"Runtime assembly '{asset.assemblyName}' references sample content '{localPath}'.");
                }
                return ScriptManagedReference.Capture(mount, localPath);
            }).ToArray();
        }
        return new ScriptAssemblyDefinition(
            asset.assemblyName,
            entry.assetPath.source,
            directory,
            asset.scope,
            isPlugin ? AssemblyDomain.InnoPlugin : AssemblyDomain.InnoScripting,
            isPlugin ? entry.assetPath.source.value : string.Empty,
            asset.references,
            managedReferences,
            asset.GetPackageReferences(),
            asset.defines,
            asset.nullable,
            asset.allowUnsafe,
            ComputeDefinitionHash(asset)
        )
        {
            editorPresentation = asset.editorPresentation
        };
    }

    private static ScriptSourceInput CreateSourceInput(
        AssetFileEntry entry,
        IAssetSourceSnapshot? candidateAssets,
        AssetPipeline assets
    ) {
        bool hasInfo = candidateAssets is null
                       ? assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
                       : candidateAssets.TryGetInfo(entry.assetPath, out info);
        if (!hasInfo || info is null || info.persistentID == Guid.Empty)
        {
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
            lease.info.contentHash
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
                asset.allowUnsafe.ToString(),
                asset.editorPresentation.ToString()
            }
                .Concat(asset.references.OrderBy(static value => value, StringComparer.Ordinal))
                .Concat(asset.defines.OrderBy(static value => value, StringComparer.Ordinal))
                .Concat(asset.managedReferences.OrderBy(static value => value, StringComparer.Ordinal))
                .Concat(asset.packageReferences.OrderBy(static value => value, StringComparer.Ordinal))
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static void ValidateManifestDefinitions(
        IReadOnlyList<AssetFileEntry> entries,
        IReadOnlyList<ScriptAssemblyDefinition> definitions,
        IReadOnlyList<PluginCandidate> plugins,
        bool includeEditor
    ) {
        foreach (PluginCandidate plugin in plugins)
        {
            string[] declared = plugin.manifest.assemblyDefinitions
                .Select(static path => (
                    path.StartsWith("Assets/", StringComparison.Ordinal)
                    ? path["Assets/".Length..]
                    : path
                ))
                .Where(path => !AssetSample.Contains(new AssetPath(plugin.sourceMount.id, path), isDirectory: false))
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
            if (includeEditor)
            {
                IEnumerable<string> declaredLibraries = plugin.manifest.managedDependencies.Where(path =>
                    !AssetSample.Contains(new AssetPath(plugin.sourceMount.id, path["Assets/".Length..]), isDirectory: false));
                IEnumerable<string> resolvedLibraries = definitions.Where(definition => definition.source == plugin.sourceMount.id)
                    .SelectMany(static definition => definition.managedReferences)
                    .Select(
                        reference => "Assets/" + Path.GetRelativePath(plugin.sourceMount.rootPath, reference.sourcePath).Replace('\\', '/')
                    );
                if (!declaredLibraries.ToHashSet(StringComparer.Ordinal).SetEquals(resolvedLibraries))
                {
                    throw new InvalidDataException(
                        $"Plugin '{plugin.manifest.pluginId}' managedDependencies do not match its assembly definitions."
                    );
                }
            }
        }
    }

    private static void ConfigureDefaultReferences(
        IReadOnlyDictionary<string, AssemblyBuilder> builders,
        IReadOnlyList<ScriptAssemblyDefinition> explicitDefinitions,
        IReadOnlyList<PluginCandidate> plugins,
        IReadOnlyDictionary<string, PluginDefaultNames> defaultNames
    ) {
        AssemblyBuilder game = builders[GAME_ASSEMBLY_NAME];
        AssemblyBuilder editor = builders[EDITOR_ASSEMBLY_NAME];
        AssemblyBuilder tests = builders[TEST_ASSEMBLY_NAME];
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
                    if (dependency.scope != ScriptAssemblyScope.Tests)
                    {
                        pluginEditor.references.Add(dependency.name);
                        samples?.references.Add(dependency.name);
                    }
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
                if (definition.scope != ScriptAssemblyScope.Tests)
                {
                    editor.references.Add(definition.name);
                }
                tests.references.Add(definition.name);
            }
        }
        editor.references.Add(GAME_ASSEMBLY_NAME);
        tests.references.Add(GAME_ASSEMBLY_NAME);
        tests.references.Add(EDITOR_ASSEMBLY_NAME);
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
                if (builder.definition.scope < dependency.definition.scope)
                {
                    throw new InvalidDataException(
                        $"{builder.definition.scope} script assembly '{builder.definition.name}' "
                        + $"cannot reference {dependency.definition.scope} assembly '{reference}'."
                    );
                }
                if (dependency.definition.editorPresentation && !builder.definition.editorPresentation)
                {
                    throw new InvalidDataException(
                        $"Script assembly '{builder.definition.name}' cannot reference presentation assembly '{reference}'."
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
                builder.definition.managedReferences,
                builder.definition.packageReferences,
                builder.definition.defines,
                builder.definition.nullable,
                builder.definition.allowUnsafe,
                builder.definition.configurationHash
            )
            {
                editorPresentation = builder.definition.editorPresentation,
                presentationRoot = builder.definition.directory,
                presentationSources = builder.presentationSources
            };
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
        [],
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
        internal List<ScriptSourceInput> presentationSources { get; } = [];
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
