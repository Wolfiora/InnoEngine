using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Inno.Extensibility.Modules;

namespace Inno.Scripting.Compiler;

internal static class ScriptIdePluginReferenceBuilder
{
    internal static IReadOnlyDictionary<string, string> Build(
        ScriptCompilerOptions options,
        ScriptSourceSet sources,
        ScriptApiReferenceSet runtimeApi,
        ScriptApiReferenceSet editorApi
    ) {
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string root = Path.Combine(options.ideDirectory, "PluginReferences");
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            if (assembly.domain != AssemblyDomain.InnoPlugin)
            {
                continue;
            }

            ScriptApiReferenceSet api = assembly.scope != ScriptAssemblyScope.Runtime
                                        ? editorApi
                                        : runtimeApi;
            string[] dependencies = assembly.references
                .Select(name => (
                    results.TryGetValue(name, out string? path)
                    ? path
                    : throw new InvalidDataException(
                        $"IDE Plugin dependency '{name}' for '{assembly.name}' is unavailable."
                    )
                ))
                .ToArray();
            ScriptManagedReference[] managedReferences = sources.GetCompilationReferences(assembly).ToArray();
            IScriptPresentationCompiler? presentation = assembly.editorPresentation ? options.presentationCompiler : null;
            string fingerprint = CreateFingerprint(assembly, api, dependencies, managedReferences, presentation?.fingerprint);
            string directory = Path.Combine(root, fingerprint);
            string outputPath = Path.Combine(directory, assembly.name + ".dll");
            if (!File.Exists(outputPath))
            {
                Directory.CreateDirectory(directory);
                Emit(assembly, api, dependencies, managedReferences, presentation?.referencePaths ?? [], outputPath);
            }
            results.Add(assembly.name, outputPath);
        }
        return results;
    }

    private static string CreateFingerprint(
        ScriptAssemblyInput assembly,
        ScriptApiReferenceSet api,
        IReadOnlyList<string> dependencies,
        IReadOnlyList<ScriptManagedReference> managedReferences,
        string? presentationFingerprint
    ) {
        string input = string.Join(
            '\n',
            new[]
            {
                assembly.name,
                assembly.definitionHash,
                api.artifactFingerprint,
                assembly.scope.ToString(),
                assembly.nullable.ToString(),
                assembly.allowUnsafe.ToString(),
                presentationFingerprint ?? string.Empty
            }.Concat(assembly.defines)
                .Concat(assembly.sources.Select(static source => source.contentHash))
                .Concat(managedReferences.Select(static reference => reference.fingerprint))
                .Concat(dependencies)
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static void Emit(
        ScriptAssemblyInput assembly,
        ScriptApiReferenceSet api,
        IReadOnlyList<string> dependencies,
        IReadOnlyList<ScriptManagedReference> managedReferences,
        IReadOnlyList<string> presentationReferences,
        string outputPath
    ) {
        string[] symbols = assembly.defines
            .Concat(assembly.scope != ScriptAssemblyScope.Runtime ? ["INNO_EDITOR"] : [])
            .Concat(["DEBUG", "TRACE"])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var parseOptions = new CSharpParseOptions(
            LanguageVersion.CSharp14,
            DocumentationMode.Parse,
            SourceCodeKind.Regular,
            preprocessorSymbols: symbols
        );
        SyntaxTree[] trees = assembly.sources.Select(source =>
            CSharpSyntaxTree.ParseText(
                SourceText.From(source.snapshotSource, Encoding.UTF8),
                parseOptions,
                source.sourcePath
            )).ToArray();
        IEnumerable<MetadataReference> references = api.environment.frameworkReferences
            .Concat(api.ideReferencePaths.Select(static path => MetadataReference.CreateFromFile(path)))
            .Concat(dependencies.Select(static path => MetadataReference.CreateFromFile(path)))
            .Concat(presentationReferences.Select(static path => MetadataReference.CreateFromFile(path)))
            .Concat(managedReferences.Select(static reference => reference.CreateReference()));
        CSharpCompilation compilation = CSharpCompilation.Create(
            assembly.name,
            trees,
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug,
                allowUnsafe: assembly.allowUnsafe,
                deterministic: true,
                nullableContextOptions: assembly.nullable
                                        ? NullableContextOptions.Enable
                                        : NullableContextOptions.Disable
            )
        );
        string temporaryPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (FileStream stream = File.Create(temporaryPath))
            {
                EmitResult result = compilation.Emit(
                    stream,
                    options: new EmitOptions(metadataOnly: true, includePrivateMembers: false)
                );
                if (!result.Success)
                {
                    string errors = string.Join(
                        Environment.NewLine,
                        result.Diagnostics
                            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                            .Select(static diagnostic => diagnostic.ToString())
                    );
                    throw new InvalidDataException(
                        $"Failed to generate IDE Plugin reference '{assembly.name}':{Environment.NewLine}{errors}"
                    );
                }
            }
            try
            {
                File.Move(temporaryPath, outputPath);
            }
            catch (IOException) when (File.Exists(outputPath))
            {
                // Another projection already published the same immutable reference.
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
