using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.IO;
using Inno.Core.Jobs;
using Inno.Core.Serialization.Generators;
using Inno.Extensibility.Modules;
using Inno.Plugins.Authoring;
using Inno.Runtime.Generators;

using EngineSeverity = Inno.Core.Diagnostics.DiagnosticSeverity;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptCompilerEngine(bool concurrentBuild = false)
{
    private const string GAME_ASSEMBLY_NAME = "Inno.GameScripts";
    private const string EDITOR_ASSEMBLY_NAME = "Inno.EditorScripts";
    private const string RUNTIME_MODULE_NAME = "RuntimeScripts";
    private const string EDITOR_MODULE_NAME = "EditorScripts";

    private readonly ScriptApiMapBuilder m_apiMaps = new();
    private readonly ScriptDeploymentContractValidator m_deploymentContracts = new();
    private readonly ScriptGenerationInventory m_inventory = new();
    private readonly ScriptSourceDiscovery m_sourceDiscovery = new();
    private readonly ScriptSourceLocations m_locations = new();
    private readonly ScriptTypeAnalyzer m_typeAnalyzer = new();
    private readonly AtomicDirectory m_atomicDirectory = new();

    private readonly DiagnosticComparer m_diagnosticComparer = new();
    private readonly ScriptCompilerCacheSerialization m_serialization = new();
    private readonly ScriptInputCache<SyntaxKey, SyntaxTree> m_syntax = new(16_384, 16L * 1_024 * 1_024);
    private readonly ScriptInputCache<ReferenceKey, MetadataReference> m_metadata = new(2_048, 512L * 1_024 * 1_024);

    internal async ValueTask<ScriptCompilationResult> CompileAsync(
        ScriptCompilerOptions options,
        AssetPipeline assets,
        PluginEnvironment plugins,
        FrameworkReferenceResolver framework,
        ScriptApiCatalog apiCatalog,
        bool includeEditor,
        ScriptRuntimeDeploymentInputs? deploymentInputs,
        Action<float, string>? reportProgress,
        ScriptCompilerSession? session,
        IAssetSourceSnapshot? sourceSnapshot = null,
        CancellationToken cancellationToken = default
    ) {
        if (includeEditor == (deploymentInputs is not null))
        {
            throw new ArgumentException(
                includeEditor
                ? "Authoring compilation cannot bind to a Player runtime."
                : "Runtime deployment compilation requires a target Player runtime directory.",
                nameof(deploymentInputs)
            );
        }
        cancellationToken.ThrowIfCancellationRequested();
        reportProgress?.Invoke(0f, "Discovering project scripts...");
        long sourceCaptureStart = Stopwatch.GetTimestamp();
        ScriptSourceSet sources = m_sourceDiscovery.Discover(
            assets,
            plugins,
            includeEditor,
            sourceSnapshot,
            options.presentationCompiler
        );
        TimeSpan sourceCapture = Stopwatch.GetElapsedTime(sourceCaptureStart);
        return await JobResourceManager.instance.RunIOAsync(async () =>
        {
            ScriptCompilationManifest manifest;
            try
            {
                using IDisposable? workers = options.retainWorkersForSdkAdmission?.Invoke();
                using IDisposable? retention = session?.RetainForSdkAdmission();
                ScriptCompilationInputs selection = options.compilationEnvironment.Capture(cancellationToken);
                manifest = await new ScriptManifestCapture(options)
                    .CaptureAsync(sources, deploymentInputs, selection, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or InvalidOperationException
                                              or BadImageFormatException
                                              or NotSupportedException)
            {
                return ScriptCompilationResult.Failure(
                    new ScriptDiagnostic(
                        deploymentInputs is not null && exception is IOException ? "INNO2012" : "INNO2014",
                        EngineSeverity.Error,
                        exception.Message,
                        null,
                        0,
                        0
                    )
                );
            }
            if (session is not null)
            {
                reportProgress?.Invoke(0.1f, "Compiling captured script inputs...");
                return await session.CompileAsync(manifest, sourceCapture, cancellationToken).ConfigureAwait(false);
            }
            return await CompileCapturedAsync(
                options,
                manifest,
                framework,
                apiCatalog,
                sourceCapture,
                reportProgress,
                cancellationToken
            ).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask<ScriptCompilationResult> CompileCapturedAsync(
        ScriptCompilerOptions options,
        ScriptCompilationManifest manifest,
        FrameworkReferenceResolver framework,
        ScriptApiCatalog apiCatalog,
        TimeSpan sourceCapture,
        Action<float, string>? reportProgress,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        manifest.Verify(options.presentationCompiler);
        ScriptSourceSet sources = manifest.sources;
        bool includeEditor = sources.includesEditor;
        ScriptRuntimeDeploymentInputs? deploymentInputs = manifest.deployment;
        var progress = new CompilationProgress(
            sources.assemblies.Sum(static assembly => assembly.sources.Count)
            + sources.assemblies.Count * 6
            + 8,
            reportProgress,
            initialCompleted: 1
        );
        progress.Record("Discovering project scripts...", sourceCapture);
        progress.Complete("Project scripts discovered.");

        progress.Begin("Building the script API profile...");
        ScriptApiProfile runtimeApi = apiCatalog.GetProfile(includeEditor: false);
        ScriptApiProfile? editorApi = includeEditor
                                      ? apiCatalog.GetProfile(includeEditor: true)
                                      : null;
        progress.Complete("Script API profile built.");
        progress.Begin("Evaluating the script SDK framework...");
        ScriptCompilationEnvironment environment = framework.Resolve(manifest, cancellationToken);
        progress.Measure("Preparing script API references...");
        using ScriptApiReferenceSet runtimeApiReferences = environment.builder.Build(
            options,
            runtimeApi,
            environment,
            cancellationToken: cancellationToken
        );
        using ScriptApiReferenceSet? editorApiReferences = editorApi is null
                                                           ? null
                                                           : environment.builder.Build(
                                                               options,
                                                               editorApi,
                                                               environment,
                                                               runtimeApi,
                                                               runtimeApiReferences,
                                                               cancellationToken
                                                           );
        progress.Complete("Script references resolved.");
        ScriptDeploymentReferenceSet? deploymentReferences = null;
        if (!includeEditor)
        {
            progress.Begin("Resolving target Player runtime references...");
            try
            {
                deploymentReferences = new ScriptDeploymentReferenceResolver().Resolve(
                    deploymentInputs!,
                    manifest.runtimeFiles!,
                    cancellationToken
                );
                IReadOnlyList<ScriptDiagnostic> contractDiagnostics = m_deploymentContracts.Validate(
                    runtimeApi,
                    runtimeApiReferences,
                    deploymentReferences,
                    cancellationToken
                );
                if (contractDiagnostics.Count > 0)
                {
                    return new ScriptCompilationResult(
                        false,
                        contractDiagnostics,
                        outputDirectory: null,
                        moduleDeployments: null,
                        stageTimings: progress.Snapshot()
                    );
                }
            }
            catch (Exception exception) when (exception is InvalidDataException
                                              or DirectoryNotFoundException
                                              or FileNotFoundException
                                              or BadImageFormatException)
            {
                return new ScriptCompilationResult(
                    false,
                    [new ScriptDiagnostic("INNO2012", EngineSeverity.Error, exception.Message, null, 0, 0)],
                    outputDirectory: null,
                    moduleDeployments: null,
                    stageTimings: progress.Snapshot()
                );
            }
            progress.Complete("Target Player runtime references resolved.");
        }
        progress.Measure("Checking script artifact keys...");
        var assemblyKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ScriptManagedReference[] managedReferences = sources.assemblies.SelectMany(static assembly => assembly.managedArtifacts)
            .DistinctBy(static reference => reference.name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (ScriptManagedReference reference in managedReferences.Concat(
            sources.assemblies.SelectMany(static assembly => assembly.packageCompileReferences)
        )) {
            if (environment.frameworkAssemblyNames.Contains(reference.name))
            {
                return new ScriptCompilationResult(
                    false,
                    [new ScriptDiagnostic(
                        "INNO2013",
                        EngineSeverity.Error,
                        $"Managed reference '{reference.name}' duplicates a framework assembly.",
                        reference.sourcePath,
                        0,
                        0
                    )],
                    outputDirectory: null,
                    moduleDeployments: null
                );
            }
        }
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            ScriptApiReferenceSet api = assembly.scope != ScriptAssemblyScope.Runtime
                                        ? editorApiReferences ?? throw new InvalidOperationException(
                                            "A runtime deployment cannot contain an editor script assembly."
                                        )
                                        : runtimeApiReferences;
            IReadOnlyList<string> defines = environment.inputs.GetDefines(assembly, includeEditor);
            assemblyKeys.Add(
                assembly.name,
                ComputeAssemblyBuildKey(
                    assembly,
                    api,
                    deploymentReferences?.fingerprint,
                    assemblyKeys,
                    defines,
                    assembly.editorPresentation ? options.presentationCompiler!.fingerprint : null
                )
            );
        }
        string buildKey = ComputeGenerationBuildKey(sources, assemblyKeys);
        string outputDirectory = Path.Combine(options.outputDirectory, buildKey);
        IReadOnlyDictionary<string, string> dependencyFingerprints = managedReferences.ToDictionary(
            static reference => reference.name + ".dll",
            static reference => reference.fingerprint,
            StringComparer.Ordinal
        );
        string[] generationFiles = GetGenerationFiles(sources, dependencyFingerprints.Keys);
        ScriptProjectInputs? projection = editorApi is null
                                          ? null
                                          : new ScriptProjectInputs(options, sources, environment, runtimeApi, editorApi);
        var artifacts = new ScriptArtifactCache(options.outputDirectory);
        ScriptCompilationResult? cachedResult;
        using (await artifacts.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            TryCreateCachedResult(
                outputDirectory,
                sources,
                generationFiles,
                dependencyFingerprints,
                out cachedResult,
                cancellationToken
            );
        }
        if (cachedResult is not null)
        {
            progress.Complete("Reused cached script assembly artifact.");
            return new ScriptCompilationResult(
                true,
                cachedResult.diagnostics,
                cachedResult.outputDirectory,
                cachedResult.moduleDeployments,
                compiledAssemblies: [],
                reusedAssemblies: sources.assemblies.Select(static assembly => assembly.name).ToArray(),
                stageTimings: progress.Snapshot()
            )
            {
                artifactFingerprints = cachedResult.artifactFingerprints,
                projectInputs = projection
            };
        }

        IReadOnlyList<MetadataReference> platformReferences = environment.frameworkReferences;

        string stagingRoot = Path.Combine(options.outputDirectory, ".staging");
        using var generationStaging = new TemporaryDirectory(stagingRoot);
        using FileLease stagingLease = artifacts.AcquireReader(generationStaging.path);
        string stagingDirectory = generationStaging.path;
        List<ScriptDiagnostic> diagnostics = [];
        List<string> compiledAssemblies = [];
        List<string> reusedAssemblies = [];
        progress.Begin("Preparing isolated Plugin module boundaries...");
        progress.Complete("Isolated Plugin module boundaries prepared.");

        // Keep the generation key source-exact. Only downstream Roslyn consumers may reuse
        // a compiled assembly when their complete reference metadata is equivalent.
        var compiledPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var referenceKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> referenced = sources.assemblies.SelectMany(static item => item.references)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            bool editor = assembly.scope != ScriptAssemblyScope.Runtime;
            ScriptApiProfile api = editor
                                   ? editorApi ?? throw new InvalidOperationException(
                                       "A runtime deployment cannot contain an editor script assembly."
                                   )
                                   : runtimeApi;
            ScriptApiReferenceSet apiReferences = editor
                                                  ? editorApiReferences ?? throw new InvalidOperationException(
                                                      "A runtime deployment cannot contain editor API references."
                                                  )
                                                  : runtimeApiReferences;
            string assemblyPath = Path.Combine(stagingDirectory, assembly.name + ".dll");
            IReadOnlyList<string> defines = environment.inputs.GetDefines(assembly, includeEditor);
            string? deploymentKey = deploymentReferences?.fingerprint;
            string ComputeKey(string? metadata)
                => ComputeAssemblyBuildKey(assembly, apiReferences, deploymentKey, referenceKeys, defines, null, metadata);

            void RecordAssembly()
            {
                compiledPaths.Add(assembly.name, assemblyPath);
                if (!referenced.Contains(assembly.name))
                {
                    return;
                }
                string? metadata = assembly.editorPresentation ? null : ReadReferenceFingerprint(assemblyPath);
                referenceKeys.Add(assembly.name, metadata is null ? assemblyKeys[assembly.name] : ComputeKey(metadata));
            }

            string cacheKey = assembly.editorPresentation || assembly.references.Count == 0
                              ? assemblyKeys[assembly.name]
                              : ComputeKey(null);
            string assemblyCacheDirectory = Path.Combine(options.outputDirectory, ".assemblies", cacheKey);
            bool reused;
            ScriptDiagnostic[] cachedDiagnostics;
            using (await artifacts.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                reused = TryCopyCachedAssembly(
                    assemblyCacheDirectory,
                    assembly.name,
                    stagingDirectory,
                    out cachedDiagnostics,
                    cancellationToken
                );
            }
            if (reused)
            {
                diagnostics.AddRange(cachedDiagnostics);
                RecordAssembly();
                reusedAssemblies.Add(assembly.name);
                progress.Complete($"Reused cached {assembly.name} assembly artifact.");
                continue;
            }

            IScriptPresentationCompiler? presentation = assembly.editorPresentation ? options.presentationCompiler : null;
            using ScriptInputCache<ReferenceKey, MetadataReference>.Borrow references = m_metadata.BeginBorrow();
            MetadataReference[] dependencyReferences = assembly.references
                .Select(reference => MetadataReference.CreateFromFile(compiledPaths[reference]))
                .Concat(sources.GetCompilationReferences(assembly).Select(reference => ResolveMetadata(reference, references)))
                .Concat(presentation?.referencePaths.Select(static path => MetadataReference.CreateFromFile(path)) ?? [])
                .ToArray();
            string assemblyStagingRoot = Path.Combine(options.outputDirectory, ".assembly-staging");
            using var assemblyStaging = new TemporaryDirectory(assemblyStagingRoot);
            string assemblyStagingDirectory = assemblyStaging.path;
            string assemblyStagingPath = Path.Combine(assemblyStagingDirectory, assembly.name + ".dll");
            CompilationResult result = await CompileAssemblyWithPresentationAsync(
                assembly.name,
                assembly,
                api,
                apiReferences,
                platformReferences.Concat(dependencyReferences).ToArray(),
                editor ? null : deploymentReferences,
                assemblyStagingPath,
                defines,
                presentation,
                progress,
                cancellationToken
            ).ConfigureAwait(false);
            diagnostics.AddRange(result.diagnostics);
            if (!result.success)
            {
                DeleteStagingDirectory(assemblyStagingDirectory);
                DeleteStagingDirectory(stagingDirectory);
                return new ScriptCompilationResult(
                    false,
                    diagnostics,
                    outputDirectory: null,
                    moduleDeployments: null,
                    stageTimings: progress.Snapshot()
                );
            }
            progress.Measure($"Publishing {assembly.name} artifacts...");
            File.WriteAllBytes(
                GetDiagnosticsPath(assemblyStagingDirectory),
                m_serialization.EncodeDiagnostics(result.diagnostics)
            );
            _ = m_inventory.Write(assemblyStagingDirectory, GetAssemblyFiles(assembly.name), cancellationToken);
            using (await artifacts.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                CommitAssemblyCache(artifacts, assemblyStagingDirectory, assemblyCacheDirectory, assembly.name, cancellationToken);
                if (!TryCopyCachedAssembly(assemblyCacheDirectory, assembly.name, stagingDirectory, out _, cancellationToken))
                {
                    throw new IOException($"Committed script assembly cache '{assembly.name}' is incomplete.");
                }
            }
            RecordAssembly();
            compiledAssemblies.Add(assembly.name);
        }

        progress.Measure("Publishing the script generation artifacts...");
        foreach (ScriptManagedReference reference in managedReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllBytes(Path.Combine(stagingDirectory, reference.name + ".dll"), reference.image.AsSpan());
        }
        File.WriteAllBytes(GetDiagnosticsPath(stagingDirectory), m_serialization.EncodeDiagnostics(diagnostics));
        IReadOnlyDictionary<string, string> fingerprints = m_inventory.Write(
            stagingDirectory,
            generationFiles,
            cancellationToken
        );
        using (await artifacts.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            fingerprints = CommitGenerationCache(
                artifacts,
                stagingDirectory,
                outputDirectory,
                sources,
                generationFiles,
                dependencyFingerprints,
                fingerprints,
                cancellationToken
            );
        }

        progress.Begin("Preparing the script reload...");
        IReadOnlyList<ScriptModuleDeployment> requests = CreateModuleDeployments(outputDirectory, sources);
        progress.Complete("Script reload prepared.");
        return new ScriptCompilationResult(
            true,
            diagnostics,
            outputDirectory,
            requests,
            compiledAssemblies,
            reusedAssemblies,
            progress.Snapshot()
        )
        {
            artifactFingerprints = fingerprints,
            projectInputs = projection
        };
    }

    private MetadataReference ResolveMetadata(
        ScriptManagedReference reference,
        ScriptInputCache<ReferenceKey, MetadataReference>.Borrow metadata
    ) {
        // Manifest verification checked the digest against these immutable bytes before admission.
        var key = new ReferenceKey(reference.sourcePath, reference.fingerprint);
        if (metadata.TryGet(key, out MetadataReference? cached)) return cached;

        MetadataReference created = reference.CreateReference();
        long bytes = reference.image.Length + sizeof(char) * ((long)key.path.Length + key.fingerprint.Length);
        metadata.Store(key, created, bytes);
        return created;
    }

    private async ValueTask<CompilationResult> CompileAssemblyWithPresentationAsync(
        string assemblyName,
        ScriptAssemblyInput assembly,
        ScriptApiProfile api,
        ScriptApiReferenceSet apiReferences,
        IReadOnlyList<MetadataReference> platformReferences,
        ScriptDeploymentReferenceSet? deploymentReferences,
        string outputPath,
        IReadOnlyList<string> defines,
        IScriptPresentationCompiler? presentation,
        CompilationProgress progress,
        CancellationToken cancellationToken
    ) {
        try
        {
            ScriptPresentationResource? resource = null;
            if (presentation is not null && assembly.presentationSources.Count != 0)
            {
                string prefix = assembly.presentationRoot.Length == 0 ? string.Empty : assembly.presentationRoot + "/";
                resource = await presentation.PrepareAsync(
                    Path.GetDirectoryName(outputPath)!,
                    assembly.presentationSources.ToDictionary(
                        source => source.assetPath.localPath[prefix.Length..],
                        static source => source.snapshotSource,
                        StringComparer.Ordinal
                    ),
                    cancellationToken
                ).ConfigureAwait(false);
            }
            CompilationResult result = await CompileAssemblyAsync(
                assemblyName,
                assembly.sources,
                api,
                apiReferences,
                platformReferences,
                deploymentReferences,
                outputPath,
                assembly.scope,
                assembly.domain,
                string.IsNullOrEmpty(assembly.ownerPluginID) ? AssetSourceID.project.value : assembly.ownerPluginID,
                defines,
                assembly.nullable,
                assembly.allowUnsafe,
                resource,
                progress,
                cancellationToken
            ).ConfigureAwait(false);
            if (result.success && resource is not null)
            {
                await presentation!.CompleteAsync(
                    outputPath,
                    platformReferences.Select(static reference => reference.Display!)
                        .Concat(ScriptApiReferenceBuilder.GetImplementationPaths(api, apiReferences.environment))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray(),
                    cancellationToken
                ).ConfigureAwait(false);
            }
            return result;
        }
        catch (Exception exception) when (presentation is not null && exception is IOException or InvalidOperationException)
        {
            return new CompilationResult(
                false,
                [new ScriptDiagnostic("INNO2015", EngineSeverity.Error, exception.Message, null, 0, 0)]
            );
        }
    }

    private async ValueTask<CompilationResult> CompileAssemblyAsync(
        string assemblyName,
        IReadOnlyList<ScriptSourceInput> sources,
        ScriptApiProfile api,
        ScriptApiReferenceSet apiReferences,
        IReadOnlyList<MetadataReference> platformReferences,
        ScriptDeploymentReferenceSet? deploymentReferences,
        string outputPath,
        ScriptAssemblyScope scope,
        AssemblyDomain domain,
        string assetSourceID,
        IReadOnlyList<string> defines,
        bool nullable,
        bool allowUnsafe,
        ScriptPresentationResource? resource,
        CompilationProgress progress,
        CancellationToken cancellationToken
    ) {
        var parseOptions = new CSharpParseOptions(
            LanguageVersion.CSharp14,
            DocumentationMode.Parse,
            SourceCodeKind.Regular,
            preprocessorSymbols: defines
        );
        using ScriptInputCache<SyntaxKey, SyntaxTree>.Borrow syntax = m_syntax.BeginBorrow();
        long symbolCharacters = parseOptions.PreprocessorSymbolNames.Sum(static symbol => (long)symbol.Length);
        var syntaxTrees = new List<SyntaxTree>(sources.Count + 1);
        for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
        {
            ScriptSourceInput sourceInput = sources[sourceIndex];
            cancellationToken.ThrowIfCancellationRequested();
            string label = $"{assemblyName} source {sourceIndex + 1}/{sources.Count}";
            progress.Begin($"Checking syntax for {label}...");
            var key = new SyntaxKey(sourceInput.sourcePath, sourceInput.snapshotSource, parseOptions);
            if (syntax.TryGet(key, out SyntaxTree? cached))
            {
                syntaxTrees.Add(cached);
                progress.Complete($"Reused syntax for {label}.");
                continue;
            }
            progress.Measure($"Parsing {label}...");
            SyntaxTree tree = CSharpSyntaxTree.ParseText(
                SourceText.From(sourceInput.snapshotSource, Encoding.UTF8),
                parseOptions,
                sourceInput.sourcePath,
                cancellationToken
            );
            syntax.Store(key, tree, sizeof(char) * (symbolCharacters + key.path.Length + key.text.Length));
            syntaxTrees.Add(tree);
            progress.Complete($"Prepared {label}.");
        }
        progress.Begin($"Preparing generated {assemblyName} sources...");
        syntaxTrees.Add(
            CSharpSyntaxTree.ParseText(
                SourceText.From(CreateGeneratedSource(assemblyName, scope, domain, assetSourceID), Encoding.UTF8),
                parseOptions,
                $"<{assemblyName}.Generated.g.cs>",
                cancellationToken
            )
        );
        progress.Complete($"Prepared generated {assemblyName} sources.");

        var validationReferences = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
        foreach (MetadataReference reference in platformReferences)
        {
            if (!string.IsNullOrWhiteSpace(reference.Display))
            {
                validationReferences[reference.Display!] = reference;
            }
        }
        foreach (string referencePath in apiReferences.runtimeReferencePaths)
        {
            validationReferences[referencePath] = MetadataReference.CreateFromFile(referencePath);
        }

        CSharpCompilation validationCompilation = CSharpCompilation.Create(
            assemblyName,
            syntaxTrees,
            validationReferences.Values,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug,
                checkOverflow: true,
                allowUnsafe: allowUnsafe,
                deterministic: true,
                concurrentBuild: concurrentBuild,
                sourceReferenceResolver: new SourceFileResolver(
                    [],
                    Environment.CurrentDirectory,
                    m_locations.CreatePathMap(sources)
                ),
                nullableContextOptions: nullable
                                        ? NullableContextOptions.Enable
                                        : NullableContextOptions.Disable
            )
        );
        var apiMapFile = new InMemoryAdditionalText(
            assemblyName + ScriptApiMapBuilder.FILE_EXTENSION,
            m_apiMaps.Build(api)
        );
        var analyzerOptions = new AnalyzerOptions([apiMapFile]);
        ImmutableArray<DiagnosticAnalyzer> analyzers = [new LogicalScriptingApiAnalyzer()];
        progress.Begin($"Validating the {assemblyName} API surface...");
        ImmutableArray<Diagnostic> analyzerDiagnostics = await validationCompilation
            .WithAnalyzers(analyzers, analyzerOptions)
            .GetAnalyzerDiagnosticsAsync(cancellationToken)
            .ConfigureAwait(false);
        progress.Complete($"Validated the {assemblyName} API surface.");
        if (analyzerDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return new CompilationResult(
                false,
                analyzerDiagnostics
                    .Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)
                    .Select(ToDiagnostic)
                    .ToArray()
            );
        }

        progress.Measure($"Binding and rewriting the {assemblyName} API surface...");
        var usingRewriter = new ScriptApiUsingRewriter(api.namespaceMappings, api.typeMappings);
        var propertyOrderRewriter = new SerializablePropertyOrderRewriter();
        var logicalReferences = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
        foreach (MetadataReference reference in platformReferences)
        {
            if (!string.IsNullOrWhiteSpace(reference.Display))
            {
                logicalReferences[reference.Display!] = reference;
            }
        }
        foreach (string referencePath in apiReferences.ideReferencePaths)
        {
            logicalReferences[referencePath] = MetadataReference.CreateFromFile(referencePath);
        }
        CSharpCompilation logicalBindings = CSharpCompilation.Create(
            assemblyName,
            syntaxTrees,
            logicalReferences.Values,
            validationCompilation.Options
        );
        SyntaxTree[] runtimeTrees = syntaxTrees
            .Select(tree => CSharpSyntaxTree.Create(
                (CSharpSyntaxNode)usingRewriter.Visit(
                    propertyOrderRewriter.Visit(
                        new ScriptStaticMemberRewriter(logicalBindings.GetSemanticModel(tree))
                            .Visit(tree.GetRoot(cancellationToken))
                    )
                )!,
                parseOptions,
                tree.FilePath,
                Encoding.UTF8
            ))
            .ToArray();
        CSharpCompilation contractCompilation = CSharpCompilation.Create(
            assemblyName,
            runtimeTrees,
            validationReferences.Values,
            validationCompilation.Options
        );
        Diagnostic[] contractErrors = contractCompilation.GetDiagnostics(cancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (contractErrors.Length > 0)
        {
            return new CompilationResult(false, contractErrors.Select(ToDiagnostic).ToArray());
        }

        IReadOnlyCollection<MetadataReference> runtimeReferences;
        if (deploymentReferences is null)
        {
            // User code has passed the same trimmed contract used by IDE projects.
            // Generated registration alone needs the owning assemblies' implementation metadata.
            Dictionary<string, MetadataReference> implementationReferences = platformReferences.ToDictionary(
                static reference => reference.Display!,
                StringComparer.OrdinalIgnoreCase
            );
            foreach (string path in ScriptApiReferenceBuilder.GetImplementationPaths(api, apiReferences.environment))
            {
                implementationReferences[path] = MetadataReference.CreateFromFile(path);
            }
            runtimeReferences = implementationReferences.Values;
        }
        else
        {
            runtimeTrees = ScriptAuthoringAnnotationRewriter.Erase(contractCompilation, api, cancellationToken);
            var targetReferences = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
            foreach (MetadataReference reference in platformReferences)
            {
                if (!string.IsNullOrWhiteSpace(reference.Display))
                {
                    targetReferences[reference.Display!] = reference;
                }
            }
            foreach (MetadataReference reference in deploymentReferences.references)
            {
                targetReferences[reference.Display!] = reference;
            }
            runtimeReferences = targetReferences.Values;
        }
        CSharpCompilation runtimeCompilation = CSharpCompilation.Create(
            assemblyName,
            runtimeTrees,
            runtimeReferences,
            validationCompilation.Options
        );
        progress.Begin($"Resolving {assemblyName} script type identities...");
        ScriptTypeAnalysisResult typeAnalysis = m_typeAnalyzer.Analyze(
            runtimeCompilation,
            sources,
            api.attachableTypes.ToDictionary(
                static value => value.implementationName,
                static value => value.kind,
                StringComparer.Ordinal
            ),
            cancellationToken
        );
        if (typeAnalysis.mappings.Count > 0)
        {
            SyntaxTree mappingTree = CSharpSyntaxTree.ParseText(
                SourceText.From(ScriptTypeAnalyzer.CreateMappingSource(typeAnalysis.mappings), Encoding.UTF8),
                parseOptions,
                $"<{assemblyName}.ScriptTypeIds.g.cs>",
                cancellationToken
            );
            runtimeCompilation = runtimeCompilation.AddSyntaxTrees(mappingTree);
        }
        progress.Complete($"Resolved {assemblyName} script type identities.");
        if (typeAnalysis.diagnostics.Any(static diagnostic => (diagnostic.severity == EngineSeverity.Error))
        ) {
            return new CompilationResult(false, typeAnalysis.diagnostics);
        }
        progress.Measure($"Generating {assemblyName} registration and serialization metadata...");
        GeneratorDriver registration = CSharpGeneratorDriver.Create(
            [
                new RuntimeModuleCatalogGenerator().AsSourceGenerator(),
                new SerializationConverterGenerator().AsSourceGenerator(),
                new SerializationMetadataGenerator().AsSourceGenerator()
            ],
            parseOptions: parseOptions
        );
        registration.RunGeneratorsAndUpdateCompilation(
            runtimeCompilation,
            out Compilation registeredCompilation,
            out ImmutableArray<Diagnostic> registrationDiagnostics,
            cancellationToken
        );
        runtimeCompilation = (CSharpCompilation)registeredCompilation;
        progress.Complete($"Generated {assemblyName} registration and serialization metadata.");
        // Emit reports compiler diagnostics. Running GetDiagnostics on this same compilation
        // first would bind every method body twice. The trimmed API check above is separate.
        Diagnostic[] preEmitDiagnostics = analyzerDiagnostics.Concat(registrationDiagnostics)
            .Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)
            .Distinct(m_diagnosticComparer)
            .ToArray();
        if (preEmitDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return new CompilationResult(
                false,
                typeAnalysis.diagnostics
                    .Concat(preEmitDiagnostics.Select(ToDiagnostic))
                    .ToArray()
            );
        }

        string pdbPath = Path.ChangeExtension(outputPath, ".pdb");
        string documentationPath = Path.ChangeExtension(outputPath, ".xml");
        progress.Begin($"Emitting {assemblyName}...");
        await using FileStream assemblyStream = File.Create(outputPath);
        await using FileStream pdbStream = File.Create(pdbPath);
        await using FileStream documentationStream = File.Create(documentationPath);
        EmitResult emit = runtimeCompilation.Emit(
            assemblyStream,
            pdbStream,
            xmlDocumentationStream: documentationStream,
            manifestResources: resource is null ? null : [new ResourceDescription(
                resource.name,
                () => File.OpenRead(resource.path),
                isPublic: true
            )],
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: cancellationToken
        );
        if (emit.Success)
        {
            await File.WriteAllBytesAsync(
                GetTypeManifestPath(outputPath),
                m_serialization.EncodeTypeManifest(typeAnalysis.manifest),
                cancellationToken
            ).ConfigureAwait(false);
        }
        progress.Complete($"Emitted {assemblyName}.");
        ScriptDiagnostic[] diagnostics = typeAnalysis.diagnostics
            .Concat(
                preEmitDiagnostics
                    .Concat(emit.Diagnostics)
                    .Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)
                    .Distinct(m_diagnosticComparer)
                    .Select(ToDiagnostic)
            )
            .ToArray();
        return new CompilationResult(emit.Success, diagnostics);
    }

    private bool TryCopyCachedAssembly(
        string cacheDirectory,
        string assemblyName,
        string destinationDirectory,
        out ScriptDiagnostic[] diagnostics,
        CancellationToken cancellationToken
    ) {
        diagnostics = [];
        string[] files = GetAssemblyFiles(assemblyName);
        string diagnosticsPath = GetDiagnosticsPath(cacheDirectory);
        if (!IsCachedAssemblyComplete(cacheDirectory, assemblyName, cancellationToken))
        {
            return false;
        }
        try
        {
            diagnostics = m_serialization.DecodeDiagnostics(File.ReadAllBytes(diagnosticsPath));
            Directory.CreateDirectory(destinationDirectory);
            foreach (string file in files.Skip(1))
            {
                File.Copy(
                    Path.Combine(cacheDirectory, file),
                    Path.Combine(destinationDirectory, file),
                    overwrite: true
                );
            }
            TryTouchCacheDirectory(cacheDirectory);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private void CommitAssemblyCache(
        ScriptArtifactCache artifacts,
        string stagingDirectory,
        string cacheDirectory,
        string assemblyName,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(cacheDirectory))
        {
            if (IsCachedAssemblyComplete(cacheDirectory, assemblyName, cancellationToken))
            {
                DeleteStagingDirectory(stagingDirectory);
                TryTouchCacheDirectory(cacheDirectory);
                return;
            }
            artifacts.Reserve(stagingDirectory, cacheDirectory);
            m_atomicDirectory.Install(stagingDirectory, cacheDirectory, cancellationToken);
            return;
        }
        artifacts.Reserve(stagingDirectory, cacheDirectory);
        m_atomicDirectory.Publish(stagingDirectory, cacheDirectory, cancellationToken);
    }

    private bool IsCachedAssemblyComplete(
        string cacheDirectory,
        string assemblyName,
        CancellationToken cancellationToken
    ) {
        string assemblyPath = Path.Combine(cacheDirectory, assemblyName + ".dll");
        try
        {
            if (m_inventory.ReadVerified(cacheDirectory, GetAssemblyFiles(assemblyName), null, cancellationToken) is null
                || !HasExpectedAssemblyIdentity(assemblyPath, assemblyName)
            ) {
                return false;
            }
            _ = m_serialization.DecodeDiagnostics(File.ReadAllBytes(GetDiagnosticsPath(cacheDirectory)));
            ScriptTypeManifest manifest = m_serialization.DecodeTypeManifest(
                File.ReadAllBytes(GetTypeManifestPath(assemblyPath))
            );
            if (!string.Equals(manifest.assemblyName, assemblyName, StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }
        catch (Exception exception) when (exception is
            InvalidOperationException
                                          or IOException
                                          or BadImageFormatException)
        {
            return false;
        }
    }

    private IReadOnlyDictionary<string, string> CommitGenerationCache(
        ScriptArtifactCache artifacts,
        string stagingDirectory,
        string outputDirectory,
        ScriptSourceSet sources,
        string[] generationFiles,
        IReadOnlyDictionary<string, string> dependencyFingerprints,
        IReadOnlyDictionary<string, string> fingerprints,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(outputDirectory))
        {
            if (TryCreateCachedResult(
                outputDirectory,
                sources,
                generationFiles,
                dependencyFingerprints,
                out ScriptCompilationResult? existing,
                cancellationToken
            )) {
                DeleteStagingDirectory(stagingDirectory);
                return existing!.artifactFingerprints;
            }
            using FileLease replacement = artifacts.AcquireExclusive(outputDirectory);
            artifacts.Reserve(stagingDirectory, outputDirectory);
            m_atomicDirectory.Install(stagingDirectory, outputDirectory, cancellationToken);
            return fingerprints;
        }
        artifacts.Reserve(stagingDirectory, outputDirectory);
        m_atomicDirectory.Publish(stagingDirectory, outputDirectory, cancellationToken);
        return fingerprints;
    }

    private bool TryCreateCachedResult(
        string outputDirectory,
        ScriptSourceSet sources,
        string[] generationFiles,
        IReadOnlyDictionary<string, string> dependencyFingerprints,
        out ScriptCompilationResult? result,
        CancellationToken cancellationToken
    ) {
        result = null;
        ScriptDiagnostic[] diagnostics;
        IReadOnlyDictionary<string, string>? fingerprints;
        try
        {
            fingerprints = m_inventory.ReadVerified(
                outputDirectory,
                generationFiles,
                dependencyFingerprints,
                cancellationToken
            );
            if (fingerprints is null)
            {
                return false;
            }
            diagnostics = m_serialization.DecodeDiagnostics(File.ReadAllBytes(GetDiagnosticsPath(outputDirectory)));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        result = new ScriptCompilationResult(
            success: true,
            diagnostics: diagnostics,
            outputDirectory: outputDirectory,
            moduleDeployments: CreateModuleDeployments(outputDirectory, sources)
        )
        {
            artifactFingerprints = fingerprints
        };
        TryTouchCacheDirectory(outputDirectory);
        return true;
    }

    private static string? ReadReferenceFingerprint(string assemblyPath)
    {
        using FileStream stream = File.OpenRead(assemblyPath);
        using var image = new PEReader(stream);
        MetadataReader metadata = image.GetMetadataReader();
        // Only normalize ordinary Roslyn modules. Unrecognized inputs keep the full source key.
        ModuleDefinition module = metadata.GetModuleDefinition();
        if (!metadata.IsAssembly
            || metadata.MetadataKind != MetadataKind.Ecma335
            || metadata.GetHeapSize(HeapIndex.Guid) != 16
            || metadata.GetGuid(module.Mvid) == Guid.Empty
            || !module.GenerationId.IsNil
            || !module.BaseGenerationId.IsNil
        ) {
            return null;
        }

        // Preserve every emitted table, including friend grants, defaults, generated and private
        // members. Method body addresses may move, but the presence of a body must still match.
        ReadOnlySpan<byte> bytes = image.GetMetadata().GetContent().AsSpan();
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendHash(hash, metadata.MetadataVersion);
        AppendHash(hash, image.PEHeaders.CoffHeader.Machine.ToString());
        AppendHash(hash, image.PEHeaders.CorHeader!.Flags.ToString());
        foreach (TableIndex table in Enum.GetValues<TableIndex>())
        {
            int count = metadata.GetTableRowCount(table);
            hash.AppendData(BitConverter.GetBytes(count));
            if (count == 0) continue;

            int offset = metadata.GetTableMetadataOffset(table);
            int width = metadata.GetTableRowSize(table);
            hash.AppendData(BitConverter.GetBytes(width));
            if (table != TableIndex.MethodDef)
            {
                hash.AppendData(bytes.Slice(offset, checked(count * width)));
                continue;
            }

            foreach (MethodDefinitionHandle method in metadata.MethodDefinitions)
            {
                bool hasBody = metadata.GetMethodDefinition(method).RelativeVirtualAddress != 0;
                hash.AppendData([(byte)(hasBody ? 1 : 0)]);
                hash.AppendData(bytes.Slice(offset + sizeof(int), width - sizeof(int)));
                offset += width;
            }
        }

        // IL ldstr tokens alone use #US. Attribute arguments and constant strings live in #Blob.
        ReadOnlySpan<HeapIndex> heaps = [HeapIndex.String, HeapIndex.Blob];
        foreach (HeapIndex heap in heaps)
        {
            int size = metadata.GetHeapSize(heap);
            hash.AppendData(BitConverter.GetBytes(size));
            hash.AppendData(bytes.Slice(metadata.GetHeapMetadataOffset(heap), size));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ComputeAssemblyBuildKey(
        ScriptAssemblyInput assembly,
        ScriptApiReferenceSet api,
        string? deploymentReferenceFingerprint,
        IReadOnlyDictionary<string, string> dependencyKeys,
        IReadOnlyList<string> defines,
        string? presentationFingerprint,
        string? referenceFingerprint = null
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendHash(hash, referenceFingerprint is null ? "Inno.ScriptAssemblyArtifact.SourceOwned" : "Inno.ScriptAssemblyReference");
        if (referenceFingerprint is not null)
        {
            AppendHash(hash, referenceFingerprint);
        }
        AppendHash(hash, typeof(ScriptCompilerEngine).Module.ModuleVersionId.ToString("N"));
        AppendHash(hash, typeof(RuntimeModuleCatalogGenerator).Module.ModuleVersionId.ToString("N"));
        AppendHash(hash, typeof(SerializationConverterGenerator).Module.ModuleVersionId.ToString("N"));
        AppendHash(hash, typeof(SerializationMetadataGenerator).Module.ModuleVersionId.ToString("N"));
        AppendHash(hash, typeof(Compilation).Module.ModuleVersionId.ToString("N"));
        AppendHash(hash, RuntimeInformation.FrameworkDescription);
        AppendHash(hash, Environment.Version.ToString());
        AppendHash(hash, assembly.name);
        AppendHash(hash, assembly.scope.ToString());
        AppendHash(hash, assembly.domain.ToString());
        AppendHash(hash, assembly.ownerPluginID);
        AppendHash(hash, assembly.definitionHash);
        AppendHash(hash, assembly.nullable.ToString());
        AppendHash(hash, assembly.allowUnsafe.ToString());
        AppendHash(hash, assembly.editorPresentation.ToString());
        if (presentationFingerprint is not null)
        {
            AppendHash(hash, presentationFingerprint);
            AppendHash(hash, assembly.presentationRoot);
            hash.AppendData(BitConverter.GetBytes(assembly.presentationSources.Count));
            foreach (ScriptSourceInput source in assembly.presentationSources)
            {
                AppendHash(hash, source.relativePath);
                AppendHash(hash, source.contentHash);
            }
        }
        hash.AppendData(BitConverter.GetBytes(defines.Count));
        foreach (string define in defines)
        {
            AppendHash(hash, define);
        }
        hash.AppendData(BitConverter.GetBytes(assembly.sources.Count));
        foreach (ScriptSourceInput source in assembly.sources)
        {
            AppendHash(hash, source.relativePath);
            AppendHash(hash, source.persistentID.ToString("N"));
            if (referenceFingerprint is null)
            {
                AppendHash(hash, source.contentHash);
            }
        }
        hash.AppendData(BitConverter.GetBytes(assembly.references.Count));
        foreach (string reference in assembly.references)
        {
            AppendHash(hash, reference);
            AppendHash(hash, dependencyKeys[reference]);
        }
        hash.AppendData(BitConverter.GetBytes(assembly.managedReferences.Count));
        hash.AppendData(BitConverter.GetBytes(assembly.packageRuntimeReferences.Count));
        hash.AppendData(BitConverter.GetBytes(assembly.packageCompileReferences.Count));
        foreach (ScriptManagedReference reference in assembly.managedArtifacts.Concat(assembly.packageCompileReferences))
        {
            AppendHash(hash, reference.name);
            AppendHash(hash, reference.fingerprint);
        }
        AppendHash(hash, api.contractFingerprint);
        AppendHash(hash, api.artifactFingerprint);
        AppendHash(hash, deploymentReferenceFingerprint ?? "Authoring");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ComputeGenerationBuildKey(
        ScriptSourceSet sources,
        IReadOnlyDictionary<string, string> assemblyKeys
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendHash(hash, "Inno.ScriptGenerationArtifact.Inventory");
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            AppendHash(hash, assembly.name);
            AppendHash(hash, assemblyKeys[assembly.name]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string[] GetGenerationFiles(
        ScriptSourceSet sources,
        IEnumerable<string> dependencyFiles
    ) {
        var files = new List<string>(sources.assemblies.Count * 4 + 1);
        files.Add("diagnostics.cache");
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            string dll = assembly.name + ".dll";
            files.Add(dll);
            files.Add(Path.ChangeExtension(dll, ".pdb"));
            files.Add(Path.ChangeExtension(dll, ".xml"));
            files.Add(GetTypeManifestPath(dll));
        }
        files.AddRange(dependencyFiles);
        files.Sort(StringComparer.Ordinal);
        return files.ToArray();
    }

    private static string[] GetAssemblyFiles(string assemblyName)
    {
        string dll = assemblyName + ".dll";
        return
        [
            "diagnostics.cache",
            dll,
            Path.ChangeExtension(dll, ".pdb"),
            Path.ChangeExtension(dll, ".xml"),
            GetTypeManifestPath(dll)
        ];
    }

    private static void DeleteStagingDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Staging data is unreachable and can be collected on the next editor idle pass.
        }
        catch (UnauthorizedAccessException)
        {
            // Staging data is unreachable and can be collected on the next editor idle pass.
        }
    }

    private static void TryTouchCacheDirectory(string path)
    {
        try
        {
            Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (UnauthorizedAccessException)
        {
            // Reuse remains valid; cache collection can rebuild this immutable entry later.
        }
        catch (IOException)
        {
            // Reuse remains valid; cache collection can rebuild this immutable entry later.
        }
    }

    private static bool HasExpectedAssemblyIdentity(
        string assemblyPath,
        string assemblyName
    ) {
        try
        {
            AssemblyName actualName = AssemblyName.GetAssemblyName(assemblyPath);
            return string.Equals(actualName.Name, assemblyName, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException)
        {
            return false;
        }
    }

    private static string GetDiagnosticsPath(string outputDirectory) => Path.Combine(outputDirectory, "diagnostics.cache");

    private static string GetTypeManifestPath(string assemblyPath) => Path.ChangeExtension(assemblyPath, ".types.cache");

    private static void AppendHash(
        IncrementalHash hash,
        string value
    ) {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }

    private static string CreateGeneratedSource(
        string assemblyName,
        ScriptAssemblyScope scriptScope,
        AssemblyDomain domain,
        string assetSourceID
    ) {
        AssemblyScope assemblyScope = scriptScope == ScriptAssemblyScope.Runtime ? AssemblyScope.Runtime : AssemblyScope.Editor;
        return $"""
            #nullable enable
            [assembly: System.Reflection.AssemblyMetadata("Inno.AssemblyDomain", "{domain}")]
            [assembly: System.Reflection.AssemblyMetadata("Inno.AssemblyScope", "{assemblyScope}")]
            [assembly: System.Reflection.AssemblyMetadata("Inno.ScriptScope", "{scriptScope}")]
            [assembly: System.Reflection.AssemblyMetadata("Inno.ScriptAssembly", "{assemblyName}")]
            [assembly: System.Reflection.AssemblyMetadata("Inno.AssetSource", "{assetSourceID}")]
            """;
    }

    private static IReadOnlyList<ScriptModuleDeployment> CreateModuleDeployments(
        string outputDirectory,
        ScriptSourceSet sources
    ) {
        ScriptAssemblyInput[] pluginAssemblies = sources.assemblies
            .Where(static assembly => assembly.domain == AssemblyDomain.InnoPlugin)
            .ToArray();
        string AssemblyPath(string name) => Path.Combine(outputDirectory, name + ".dll");
        Dictionary<string, string> pluginModules = pluginAssemblies
            .Select(static assembly => assembly.ownerPluginID)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(static pluginID => pluginID, static pluginID => "Plugin." + pluginID, StringComparer.Ordinal);
        Dictionary<string, ScriptAssemblyInput> assembliesByName = sources.assemblies.ToDictionary(
            static assembly => assembly.name,
            StringComparer.OrdinalIgnoreCase
        );
        List<ScriptModuleDeployment> requests = [];
        foreach (IGrouping<string, ScriptAssemblyInput> group in pluginAssemblies
            .GroupBy(static assembly => assembly.ownerPluginID, StringComparer.Ordinal)
            .OrderBy(static group => group.Key, StringComparer.Ordinal)
        ) {
            ScriptAssemblyInput[] owned = group
                .OrderBy(static assembly => assembly.scope)
                .ThenBy(static assembly => assembly.name, StringComparer.Ordinal)
                .ToArray();
            ScriptAssemblyInput main = owned[0];
            Dictionary<string, AssemblyScope> managedScopes = GetManagedDependencyScopes(owned);
            string[] dependencies = owned
                .SelectMany(static assembly => assembly.references)
                .Select(reference => assembliesByName[reference].ownerPluginID)
                .Where(owner => (
                    !string.IsNullOrEmpty(owner)
                    && !string.Equals(owner, group.Key, StringComparison.Ordinal)
                ))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static value => value, StringComparer.Ordinal)
                .Select(owner => pluginModules[owner])
                .ToArray();
            requests.Add(
                new ScriptModuleDeployment(
                    pluginModules[group.Key],
                    AssemblyPath(main.name),
                    AssemblyDomain.InnoPlugin,
                    main.scope == ScriptAssemblyScope.Runtime ? AssemblyScope.Runtime : AssemblyScope.Editor,
                    owned
                        .Where(assembly => !ReferenceEquals(assembly, main))
                        .Select(assembly => AssemblyPath(assembly.name))
                        .Concat(managedScopes.Keys.Select(AssemblyPath))
                        .ToArray(),
                    dependencies,
                    owned.Select(static assembly => new KeyValuePair<string, AssemblyScope>(
                        assembly.name,
                        assembly.scope == ScriptAssemblyScope.Runtime ? AssemblyScope.Runtime : AssemblyScope.Editor
                    )).Concat(managedScopes).ToDictionary(StringComparer.OrdinalIgnoreCase),
                    managedScopes.Keys.ToArray()
                )
            );
        }
        ScriptAssemblyInput[] runtimeAssemblies = sources.assemblies
            .Where(static assembly => (
                assembly.domain == AssemblyDomain.InnoScripting
                && assembly.scope == ScriptAssemblyScope.Runtime
            ))
            .ToArray();
        ScriptAssemblyInput[] editorAssemblies = sources.assemblies
            .Where(static assembly => (
                assembly.domain == AssemblyDomain.InnoScripting
                && assembly.scope != ScriptAssemblyScope.Runtime
            ))
            .ToArray();
        string[] pluginModuleNames = pluginModules.Values
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();
        string[] runtimeDependencies = GetManagedDependencyScopes(runtimeAssemblies).Keys.ToArray();
        requests.Add(
            new ScriptModuleDeployment(
                RUNTIME_MODULE_NAME,
                AssemblyPath(GAME_ASSEMBLY_NAME),
                AssemblyDomain.InnoScripting,
                AssemblyScope.Runtime,
                runtimeAssemblies
                    .Where(static assembly => assembly.name != GAME_ASSEMBLY_NAME)
                    .Select(assembly => AssemblyPath(assembly.name))
                    .Concat(runtimeDependencies.Select(AssemblyPath))
                    .ToArray(),
                pluginModuleNames,
                managedDependencyNames: runtimeDependencies
            )
        );
        if (sources.includesEditor)
        {
            string[] editorDependencies = GetManagedDependencyScopes(editorAssemblies).Keys.ToArray();
            requests.Add(
                new ScriptModuleDeployment(
                    EDITOR_MODULE_NAME,
                    AssemblyPath(EDITOR_ASSEMBLY_NAME),
                    AssemblyDomain.InnoScripting,
                    AssemblyScope.Editor,
                    editorAssemblies
                        .Where(static assembly => assembly.name != EDITOR_ASSEMBLY_NAME)
                        .Select(assembly => AssemblyPath(assembly.name))
                        .Concat(editorDependencies.Select(AssemblyPath))
                        .ToArray(),
                    pluginModuleNames.Concat([RUNTIME_MODULE_NAME]).ToArray(),
                    editorAssemblies.ToDictionary(
                        static assembly => assembly.name,
                        static _ => AssemblyScope.Editor,
                        StringComparer.OrdinalIgnoreCase
                    ),
                    editorDependencies
                )
            );
        }
        return requests;
    }

    private static Dictionary<string, AssemblyScope> GetManagedDependencyScopes(IEnumerable<ScriptAssemblyInput> assemblies)
        => assemblies
            .SelectMany(static assembly => assembly.managedArtifacts.Select(reference => (
                reference.name,
                scope: assembly.scope == ScriptAssemblyScope.Runtime ? AssemblyScope.Runtime : AssemblyScope.Editor
            )))
            .GroupBy(static reference => reference.name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                static group => group.Key,
                static group => (
                    group.Any(static reference => reference.scope == AssemblyScope.Runtime)
                    ? AssemblyScope.Runtime
                    : AssemblyScope.Editor
                ),
                StringComparer.OrdinalIgnoreCase
            );

    private static ScriptDiagnostic ToDiagnostic(Diagnostic diagnostic)
    {
        FileLinePositionSpan location = diagnostic.Location.GetLineSpan();
        return new ScriptDiagnostic(
            diagnostic.Id,
            diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => EngineSeverity.Error,
                DiagnosticSeverity.Warning => EngineSeverity.Warning,
                _ => EngineSeverity.Info
            },
            diagnostic.GetMessage(),
            string.IsNullOrWhiteSpace(location.Path) ? null : location.Path,
            location.IsValid ? location.StartLinePosition.Line + 1 : 0,
            location.IsValid ? location.StartLinePosition.Character + 1 : 0
        );
    }

    private readonly record struct SyntaxKey(
        string path,
        string text,
        CSharpParseOptions options
    );

    private readonly record struct ReferenceKey(
        string path,
        string fingerprint
    );

    private sealed class CompilationProgress
    {
        private readonly Action<float, string>? m_report;
        private readonly List<ScriptCompilationStageTiming> m_timings = [];
        private readonly Stopwatch m_stageStopwatch = new();
        private readonly int m_total;
        private string? m_stage;
        private int m_completed;

        internal CompilationProgress(
            int total,
            Action<float, string>? report,
            int initialCompleted = 0
        ) {
            m_total = Math.Max(1, total);
            m_report = report;
            m_completed = Math.Clamp(initialCompleted, 0, m_total);
        }

        internal void Begin(string status)
        {
            Measure(status);
            m_report?.Invoke((float)m_completed / m_total, status);
        }

        internal void Complete(string status)
        {
            FinishCurrentStage();
            m_completed++;
            m_report?.Invoke(Math.Min(1f, (float)m_completed / m_total), status);
        }

        internal void Measure(string stage)
        {
            FinishCurrentStage();
            m_stage = stage;
            m_stageStopwatch.Restart();
        }

        internal void Record(
            string stage,
            TimeSpan elapsed
        ) => m_timings.Add(new ScriptCompilationStageTiming(stage, elapsed));

        internal IReadOnlyList<ScriptCompilationStageTiming> Snapshot()
        {
            FinishCurrentStage();
            return m_timings.ToArray();
        }

        private void FinishCurrentStage()
        {
            if (m_stage is null)
            {
                return;
            }
            m_stageStopwatch.Stop();
            m_timings.Add(new ScriptCompilationStageTiming(m_stage, m_stageStopwatch.Elapsed));
            m_stage = null;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory(string root)
        {
            Directory.CreateDirectory(root);
            this.path = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
        }

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose() => DeleteStagingDirectory(path);

        internal string path { get; }
    }

    private sealed record CompilationResult(
        bool success,
        IReadOnlyList<ScriptDiagnostic> diagnostics
    );

    private sealed class InMemoryAdditionalText : AdditionalText
    {
        private readonly SourceText m_text;

        internal InMemoryAdditionalText(
            string path,
            string text
        ) {
            this.Path = path;
            m_text = SourceText.From(text, Encoding.UTF8);
        }

        /// <summary>
        /// Gets the normalized path used by the current operation.
        /// </summary>
        public override string Path { get; }

        /// <summary>
        /// Retrieves the requested text value from current authoritative state.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token that cancels the operation before it commits.
        /// </param>
        /// <returns>
        /// The validated source text that represents the completed operation.
        /// </returns>
        public override SourceText GetText(CancellationToken cancellationToken = default) => m_text;
    }

    private sealed class DiagnosticComparer : IEqualityComparer<Diagnostic>
    {
        /// <summary>
        /// Determines whether this value and the supplied value represent the same logical state.
        /// </summary>
        /// <param name="left">
        /// The left consumed by equals; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <param name="right">
        /// The right consumed by equals; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        public bool Equals(
            Diagnostic? left,
            Diagnostic? right
        ) {
            if (ReferenceEquals(left, right))
            {
                return true;
            }
            if (left is null || right is null)
            {
                return false;
            }
            FileLinePositionSpan leftLocation = left.Location.GetLineSpan();
            FileLinePositionSpan rightLocation = right.Location.GetLineSpan();
            return string.Equals(left.Id, right.Id, StringComparison.Ordinal)
                   && string.Equals(left.GetMessage(), right.GetMessage(), StringComparison.Ordinal)
                   && string.Equals(leftLocation.Path, rightLocation.Path, StringComparison.Ordinal)
                   && leftLocation.StartLinePosition.Equals(rightLocation.StartLinePosition);
        }

        /// <summary>
        /// Computes a hash code consistent with the implemented equality contract.
        /// </summary>
        /// <param name="diagnostic">
        /// The diagnostic consumed by get hash code; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The scalar result calculated from the supplied inputs.
        /// </returns>
        public int GetHashCode(Diagnostic diagnostic)
        {
            FileLinePositionSpan location = diagnostic.Location.GetLineSpan();
            return HashCode.Combine(diagnostic.Id, diagnostic.GetMessage(), location.Path, location.StartLinePosition);
        }
    }
}
