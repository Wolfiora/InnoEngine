using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptDeploymentInputTests : ScriptingPipelineFixture
{
    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("contract")]
    public void RejectsGeneratorInputsBeforeSourceCompilationAndPreservesPublishedArtifacts(string failure)
    {
        m_fixture.Write("Value.cs", "public sealed class Value { public int number => 7; }");
        string directory = m_fixture.CreateDeploymentRuntime();
        ScriptCompilationResult first = m_fixture.CompileRuntimeDeployment(directory);
        Assert.True(first.success, FormatDiagnostics(first));
        Dictionary<string, byte[]> artifacts = first.runtimeAssemblyPaths.ToDictionary(
            static path => path,
            static path => SHA256.HashData(File.ReadAllBytes(path))
        );
        string generatorPath = Path.Combine(directory, "Inno.Runtime.Generators.dll");
        switch (failure)
        {
            case "missing":
                File.Delete(generatorPath);
                break;
            case "corrupt":
                File.WriteAllBytes(generatorPath, [1, 2, 3]);
                break;
            case "contract":
                WriteAssembly(generatorPath, """
                    [assembly: System.Reflection.AssemblyMetadata("Inno.ScriptingGeneratorContract", "different-inputs")]
                    public sealed class DifferentGenerator {}
                    """);
                break;
        }
        var progress = new Stages();
        ScriptCompilationResult rejected = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, static value => value.id == "INNO2012" && value.message.Contains("Inno.Runtime.Generators"));
        Assert.DoesNotContain(progress.values, static value => value.Contains("script type identities", StringComparison.Ordinal));
        Assert.Empty(rejected.compiledAssemblyNames);
        foreach ((string path, byte[] hash) in artifacts)
        {
            Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsMissingOrChangedRuntimeApiBeforeCompilingAnUnrelatedScript(bool changedMember)
    {
        m_fixture.Write("Value.cs", "public sealed class Value {}");
        string directory = m_fixture.CreateDeploymentRuntime();
        string graphPath = Path.Combine(directory, "Inno.Core.Graphs.dll");
        if (changedMember)
        {
            WriteAssembly(graphPath, "namespace Inno.Core.Graphs; public sealed class GraphDocument {}");
        }
        else
        {
            File.Delete(graphPath);
        }
        var progress = new Stages();
        ScriptCompilationResult rejected = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, value => (
            value.id == "INNO2013"
            && value.filePath == "Inno.Core.Graphs.dll"
            && (!changedMember || value.message.Contains("Clone", StringComparison.Ordinal))
        ));
        Assert.DoesNotContain(progress.values, static value => value.Contains("script type identities", StringComparison.Ordinal));
    }

    [Fact]
    public void CompilationUsesTheValidatedReferenceBytesAfterInputFilesChange()
    {
        m_fixture.Write("GraphValue.cs", """
            using InnoEngine.Graphs;
            public sealed class GraphValue
            {
                public GraphDocument Copy(GraphDocument source) => source.Clone();
            }
            """);
        string directory = m_fixture.CreateDeploymentRuntime();
        string graphPath = Path.Combine(directory, "Inno.Core.Graphs.dll");
        var progress = new Stages
        {
            onStage = stage =>
            {
                if (stage == "Target Player runtime references resolved.")
                {
                    File.Delete(graphPath);
                }
            }
        };
        ScriptCompilationResult result = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.False(File.Exists(graphPath));
        Assert.NotEmpty(result.compiledAssemblyNames);
    }

    private void WriteAssembly(
        string path,
        string source
    ) {
        CSharpCompilation compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(path),
            [CSharpSyntaxTree.ParseText(source)],
            m_fixture.compilationEnvironment.Capture().frameworkReferences
                .Select(static reference => MetadataReference.CreateFromFile(reference)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using FileStream output = File.Create(path);
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    private sealed class Stages : IProgress<ScriptCompilationProgress>
    {
        public void Report(ScriptCompilationProgress value)
        {
            values.Add(value.stage);
            onStage?.Invoke(value.stage);
        }

        internal List<string> values { get; } = [];
        internal Action<string>? onStage { get; init; }
    }
}
