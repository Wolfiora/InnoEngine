using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.IO;
using Inno.Extensibility.Modules;
using Inno.Plugins.Authoring;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptProjectGenerator
{
    private const string EDITOR_COMPILATION_SYMBOL = "INNO_EDITOR";

    private readonly IReadOnlyList<string> m_ideContentFileExtensions =
    [
        ".ishadersource"
    ];

    internal void Generate(
        ScriptCompilerOptions options,
        AssetPipeline assets,
        PluginEnvironment plugins,
        FrameworkReferenceResolver framework,
        ScriptApiCatalog apiCatalog,
        ScriptProjectInputs? projectInputs,
        CancellationToken cancellationToken
    ) {
        if (projectInputs is not null && !ReferenceEquals(projectInputs.owner, options))
        {
            throw new ArgumentException("IDE projection inputs belong to another script compiler.", nameof(projectInputs));
        }
        if (projectInputs is null)
        {
            ScriptSourceSet discovered = ScriptSourceSet.Discover(
                assets,
                plugins,
                includeEditor: true,
                presentationCompiler: options.presentationCompiler
            );
            ScriptCompilationManifest manifest = new ScriptManifestCapture(options)
                .CaptureAsync(discovered, null, cancellationToken)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            projectInputs = new ScriptProjectInputs(
                options,
                manifest.sources,
                framework.Resolve(manifest, cancellationToken),
                apiCatalog.GetProfile(includeEditor: false),
                apiCatalog.GetProfile(includeEditor: true)
            );
        }
        Publish(projectInputs, cancellationToken);
    }

    internal void Publish(
        ScriptProjectInputs projectInputs,
        CancellationToken cancellationToken
    ) {
        ScriptCompilerOptions options = projectInputs.owner;
        ScriptSourceSet sources = projectInputs.sources;
        Directory.CreateDirectory(options.projectRootDirectory);
        string referenceRoot = Path.Combine(options.ideDirectory, "References");
        string packageRoot = Path.Combine(referenceRoot, "Packages");
        string gate = PathBoundary.RequireUnlinkedPath(options.projectRootDirectory, Path.Combine(referenceRoot, "projection.lock"));
        using FileLease publication = FileLease.AcquireAsync(gate, Timeout.InfiniteTimeSpan, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        ScriptAssemblyInput[] userAssemblies = sources.assemblies
            .Where(static assembly => assembly.domain == AssemblyDomain.InnoScripting)
            .ToArray();
        ScriptApiProfile runtimeApi = projectInputs.runtimeApi;
        ScriptApiProfile editorApi = projectInputs.editorApi;
        ScriptCompilationEnvironment environment = projectInputs.environment;
        using ScriptApiReferenceSet runtimeApiReferences = environment.builder.Build(
            options,
            runtimeApi,
            environment,
            cancellationToken: cancellationToken
        );
        using ScriptApiReferenceSet editorApiReferences = environment.builder.Build(
            options,
            editorApi,
            environment,
            runtimeApi,
            runtimeApiReferences,
            cancellationToken
        );
        IReadOnlyDictionary<string, string> pluginReferences = ScriptIdePluginReferenceBuilder.Build(
            options,
            sources,
            runtimeApiReferences,
            editorApiReferences
        );
        cancellationToken.ThrowIfCancellationRequested();
        RemoveStalePluginProjectionFiles(options);
        string apiMapDirectory = Path.Combine(options.ideDirectory, "ScriptApiMaps");
        Directory.CreateDirectory(apiMapDirectory);
        string codeAnalysisPath = CopyCodeAnalysisAssembly(options.ideDirectory);
        var packagePaths = new Dictionary<(string name, string fingerprint), string>();
        foreach (ScriptAssemblyInput assembly in userAssemblies)
        {
            foreach (ScriptManagedReference reference in assembly.packageCompileReferences)
            {
                (string name, string fingerprint) key = (reference.name, reference.fingerprint);
                if (!packagePaths.ContainsKey(key))
                {
                    packagePaths.Add(key, PublishPackageReference(packageRoot, reference));
                }
            }
            bool editor = assembly.scope != ScriptAssemblyScope.Runtime;
            ScriptApiProfile api = editor ? editorApi : runtimeApi;
            ScriptApiReferenceSet references = editor ? editorApiReferences : runtimeApiReferences;
            string apiMapPath = Path.Combine(apiMapDirectory, assembly.name + ScriptApiMapBuilder.FILE_EXTENSION);
            File.WriteAllText(apiMapPath, ScriptApiMapBuilder.Build(api));
            CreateProject(
                assembly.name,
                ToProjectRelativePaths(options, assembly.sources.Select(static source => source.sourcePath).ToArray()),
                api,
                references,
                ResolvePluginReferences(sources, assembly, pluginReferences)
                    .Concat(sources.GetManagedReferences(assembly).Select(static reference => reference.sourcePath))
                    .Concat(assembly.editorPresentation ? options.presentationCompiler!.referencePaths : [])
                    .ToArray(),
                apiMapPath,
                codeAnalysisPath,
                assembly.references
                    .Where(reference => userAssemblies.Any(candidate => string.Equals(
                        candidate.name,
                        reference,
                        StringComparison.OrdinalIgnoreCase
                    )))
                    .Select(static reference => reference + ".csproj")
                    .ToArray(),
                assembly.defines
                    .Concat(editor ? [EDITOR_COMPILATION_SYMBOL] : [])
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static value => value, StringComparer.Ordinal)
                    .ToArray(),
                assembly.nullable,
                assembly.allowUnsafe,
                assembly.packageCompileReferences.Select(reference => (
                    packagePaths[(reference.name, reference.fingerprint)],
                    reference.sourcePath
                )).ToArray(),
                ScriptSourceLocations.CreateProjectPathMap(assembly.sources)
            )
                .Save(Path.Combine(options.projectRootDirectory, assembly.name + ".csproj"));
        }
        File.WriteAllText(
            Path.Combine(options.projectRootDirectory, "InnoProject.sln"),
            CreateSolution(userAssemblies)
        );
        new ScriptApiArtifactCache().Collect(referenceRoot, packagePaths.Values.Select(Path.GetDirectoryName));
    }

    private string[] ResolvePluginReferences(
        ScriptSourceSet sources,
        ScriptAssemblyInput userAssembly,
        IReadOnlyDictionary<string, string> pluginReferences
    ) {
        IReadOnlyDictionary<string, ScriptAssemblyInput> assemblies = sources.assemblies.ToDictionary(
            static assembly => assembly.name,
            StringComparer.OrdinalIgnoreCase
        );
        var pending = new Queue<string>(userAssembly.references);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> references = [];
        while (pending.Count > 0)
        {
            string name = pending.Dequeue();
            if (!visited.Add(name) || !assemblies.TryGetValue(name, out ScriptAssemblyInput? dependency))
            {
                continue;
            }
            foreach (string transitiveReference in dependency.references)
            {
                pending.Enqueue(transitiveReference);
            }
            if (dependency.domain != AssemblyDomain.InnoPlugin)
            {
                continue;
            }
            if (!pluginReferences.TryGetValue(dependency.name, out string? path))
            {
                throw new InvalidDataException($"IDE Plugin reference '{dependency.name}' was not generated.");
            }
            references.Add(path);
        }
        return references
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
    }

    private void RemoveStalePluginProjectionFiles(ScriptCompilerOptions options)
    {
        foreach (string path in Directory.EnumerateFiles(
            options.projectRootDirectory,
            "Inno.Plugin.*.csproj",
            SearchOption.TopDirectoryOnly
        )) {
            File.Delete(path);
        }
        string apiMapDirectory = Path.Combine(options.ideDirectory, "ScriptApiMaps");
        if (!Directory.Exists(apiMapDirectory))
        {
            return;
        }
        foreach (string path in Directory.EnumerateFiles(
            apiMapDirectory,
            "Inno.Plugin.*" + ScriptApiMapBuilder.FILE_EXTENSION,
            SearchOption.TopDirectoryOnly
        )) {
            File.Delete(path);
        }
    }

    private string CopyCodeAnalysisAssembly(string ideDirectory)
    {
        string analyzerDirectory = Path.Combine(ideDirectory, "Analyzers");
        Directory.CreateDirectory(analyzerDirectory);
        string sourcePath = typeof(LogicalScriptingApiAnalyzer).Assembly.Location;
        string destinationPath = Path.Combine(analyzerDirectory, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, destinationPath, overwrite: true);
        return destinationPath;
    }

    private XDocument CreateProject(
        string assemblyName,
        IReadOnlyList<string> sourcePaths,
        ScriptApiProfile api,
        ScriptApiReferenceSet apiReferences,
        IReadOnlyList<string> additionalReferences,
        string apiMapPath,
        string codeAnalysisPath,
        IReadOnlyList<string> projectReferences,
        IReadOnlyList<string> defines,
        bool nullable,
        bool allowUnsafe,
        IReadOnlyList<(string path, string origin)> packageCompileReferences,
        string sourcePathMap
    ) {
        string frozenDefines = string.Join(
            ";",
            defines.Concat(apiReferences.environment.inputs.predefinedSymbols).Distinct(StringComparer.Ordinal)
        );
        var earlyPropertyGroup = new XElement(
            "PropertyGroup",
            new XElement("ImportDirectoryBuildProps", "false"),
            new XElement("ImportDirectoryBuildTargets", "false"),
            new XElement("BaseOutputPath", "Library/IDE/bin/" + assemblyName + "/"),
            new XElement("BaseIntermediateOutputPath", "Library/IDE/obj/" + assemblyName + "/"),
            new XElement("MSBuildProjectExtensionsPath", "Library/IDE/obj/" + assemblyName + "/"),
            new XElement("RestoreOutputPath", "Library/IDE/obj/" + assemblyName + "/")
        );
        var propertyGroup = new XElement(
            "PropertyGroup",
            new XElement("TargetFramework", ScriptCompilationEnvironment.TARGET_FRAMEWORK),
            new XElement("AssemblyName", assemblyName),
            new XElement("InnoScriptReferenceIdentity", apiReferences.artifactFingerprint),
            new XElement("DefaultItemExcludes", "$(DefaultItemExcludes);Library/**"),
            new XElement("EnableDefaultItems", "false"),
            new XElement("EnableDefaultCompileItems", "false"),
            new XElement("ImplicitUsings", "disable"),
            new XElement("Nullable", nullable ? "enable" : "disable"),
            new XElement("AllowUnsafeBlocks", allowUnsafe ? "true" : "false"),
            new XElement("DisableImplicitFrameworkReferences", "true"),
            new XElement("DisableImplicitFrameworkDefines", "true"),
            new XElement("DisableImplicitConfigurationDefines", "true"),
            new XElement("NoStdLib", "true"),
            new XElement("DefineConstants", frozenDefines),
            new XElement("PathMap", sourcePathMap),
            new XElement("LangVersion", ScriptCompilationEnvironment.LANGUAGE_VERSION)
        );
        var compileGroup = new XElement(
            "ItemGroup",
            sourcePaths.Select(static path => new XElement("Compile", new XAttribute("Include", path)))
        );
        var contentGroup = new XElement(
            "ItemGroup",
            m_ideContentFileExtensions.Select(static extension =>
                new XElement("None", new XAttribute("Include", $"Assets/**/*{extension}")))
        );

        var referenceGroup = new XElement("ItemGroup");
        foreach (string path in apiReferences.ideReferencePaths.Concat(apiReferences.environment.inputs.frameworkReferences))
        {
            AddReference(referenceGroup, path);
        }
        foreach (string path in additionalReferences
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static value => value, StringComparer.Ordinal)
        ) {
            AddReference(referenceGroup, path);
        }

        foreach ((string path, string origin) in packageCompileReferences)
        {
            AddReference(referenceGroup, path, origin);
        }

        var folderGroup = new XElement("ItemGroup", new XElement("Folder", new XAttribute("Include", "Assets/")));
        var codeAnalysisGroup = new XElement(
            "ItemGroup",
            new XElement("Analyzer", new XAttribute("Include", codeAnalysisPath), new XElement("Visible", "false")),
            new XElement("AdditionalFiles", new XAttribute("Include", apiMapPath), new XElement("Visible", "false"))
        );
        var project = new XElement(
            "Project",
            earlyPropertyGroup,
            new XElement("Import", new XAttribute("Project", "Sdk.props"), new XAttribute("Sdk", "Microsoft.NET.Sdk")),
            propertyGroup,
            compileGroup,
            contentGroup,
            referenceGroup,
            codeAnalysisGroup
        );
        project.Add(
            new XElement(
                "Target",
                new XAttribute("Name", "ValidateInnoScriptSdk"),
                new XAttribute("BeforeTargets", "ResolveReferences"),
                new XElement(
                    "Error",
                    new XAttribute(
                        "Condition",
                        "'$(NETCoreSdkVersion)' != '" + apiReferences.environment.inputs.sdkIdentity + "'"
                    ),
                    new XAttribute(
                        "Text",
                        "The IDE selected a different SDK from the active script compilation. Regenerate project files with the intended SDK selection."
                    )
                )
            )
        );
        XElement validation = project.Elements("Target").Single();
        foreach ((string property, string expected) in new[]
        {
            ("TargetFramework", ScriptCompilationEnvironment.TARGET_FRAMEWORK),
            ("LangVersion", ScriptCompilationEnvironment.LANGUAGE_VERSION),
            ("ImplicitUsings", "disable"),
            ("DisableImplicitFrameworkReferences", "true"),
            ("DisableImplicitFrameworkDefines", "true"),
            ("NoStdLib", "true"),
            ("DisableImplicitConfigurationDefines", "true"),
            ("Nullable", nullable ? "enable" : "disable"),
            ("AllowUnsafeBlocks", allowUnsafe ? "true" : "false"),
            ("DefineConstants", frozenDefines)
        }) {
            string condition = property == "DefineConstants"
                               ? "$([System.String]::CompareOrdinal('$(DefineConstants)', '" + expected + "')) != 0"
                               : "'$(" + property + ")' != '" + expected + "'";
            validation.Add(
                new XElement(
                    "Error",
                    new XAttribute("Condition", condition),
                    new XAttribute(
                        "Text",
                        "The IDE compiler input '"
                        + property
                        + "' differs from the active script contract. Actual: '$("
                        + property
                        + ")'. Expected: '"
                        + expected
                        + "'. Regenerate project files instead of overriding derived compiler inputs."
                    )
                )
            );
        }
        project.Add(folderGroup);
        if (projectReferences.Count > 0)
        {
            project.Add(
                new XElement(
                    "ItemGroup",
                    projectReferences.Select(static reference =>
                        new XElement("ProjectReference", new XAttribute("Include", reference)))
                )
            );
        }
        project.Add(
            new XElement("Import", new XAttribute("Project", "Sdk.targets"), new XAttribute("Sdk", "Microsoft.NET.Sdk"))
        );
        return new XDocument(project);
    }

    private string[] ToProjectRelativePaths(
        ScriptCompilerOptions options,
        IReadOnlyList<string> absolutePaths
    ) => absolutePaths
        .Select(path => Path.GetRelativePath(options.projectRootDirectory, path).Replace('\\', '/'))
        .OrderBy(static path => path, StringComparer.Ordinal)
        .ToArray();

    private string PublishPackageReference(
        string root,
        ScriptManagedReference reference
    ) {
        string file = Path.Combine(root, reference.fingerprint, Path.GetFileName(reference.sourcePath));
        string path = PathBoundary.RequireUnlinkedPath(root, file);
        if (File.Exists(path))
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length == reference.image.Length
                && Convert.ToHexString(SHA256.HashData(stream)) == reference.fingerprint
            ) {
                return path;
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllBytes(path, reference.image.AsSpan(), overwrite: true);
        return path;
    }

    private void AddReference(
        XElement group,
        string path,
        string? documentationSource = null
    ) {
        var reference = new XElement(
            "Reference",
            new XAttribute("Include", Path.GetFileNameWithoutExtension(path)),
            new XElement("HintPath", path),
            new XElement("Private", "false")
        );
        string documentationPath = Path.ChangeExtension(documentationSource ?? path, ".xml");
        if (File.Exists(documentationPath))
        {
            reference.Add(new XElement("DocumentationFile", documentationPath));
        }
        group.Add(reference);
    }

    private string CreateSolution(IReadOnlyList<ScriptAssemblyInput> assemblies)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Microsoft Visual Studio Solution File, Format Version 12.00");
        builder.AppendLine("# Visual Studio Version 17");
        builder.AppendLine("VisualStudioVersion = 17.0.31903.59");
        builder.AppendLine("MinimumVisualStudioVersion = 10.0.40219.1");
        foreach (ScriptAssemblyInput assembly in assemblies)
        {
            string id = FormatProjectID(assembly.name);
            builder.AppendLine(
                $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = "
                + $"\"{assembly.name}\", \"{assembly.name}.csproj\", \"{id}\""
            );
            builder.AppendLine("EndProject");
        }
        builder.AppendLine("Global");
        builder.AppendLine("\tGlobalSection(SolutionConfigurationPlatforms) = preSolution");
        builder.AppendLine("\t\tDebug|Any CPU = Debug|Any CPU");
        builder.AppendLine("\tEndGlobalSection");
        builder.AppendLine("\tGlobalSection(ProjectConfigurationPlatforms) = postSolution");
        foreach (ScriptAssemblyInput assembly in assemblies)
        {
            string id = FormatProjectID(assembly.name);
            builder.AppendLine($"\t\t{id}.Debug|Any CPU.ActiveCfg = Debug|Any CPU");
            builder.AppendLine($"\t\t{id}.Debug|Any CPU.Build.0 = Debug|Any CPU");
        }
        builder.AppendLine("\tEndGlobalSection");
        builder.AppendLine("EndGlobal");
        return builder.ToString();
    }

    private string FormatProjectID(string assemblyName)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes("Inno.ScriptProject:" + assemblyName));
        return "{" + new Guid(bytes.AsSpan(0, 16)).ToString().ToUpperInvariant() + "}";
    }
}
