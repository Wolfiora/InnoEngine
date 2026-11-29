using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace Inno.Tooling.Architecture.Integration.Tests;

[Collection("Architecture diagnostics")]
public sealed class ArchitectureSymbolTests
{
    [Fact]
    public void SourceOnlyDefersInheritedXmlButCompiledAcceptanceStillRejectsAnUnrelatedMethod()
    {
        using var fixture = new SymbolFixture();
        const string C_PROJECT = "src/foundation/core/Inno.Core.Probe";
        const string C_SOURCE = """
            namespace Inno.Core.Probe;
            public sealed class Probe
            {
                /// <inheritdoc />
                public int Read() => 1;
            }
            """;
        fixture.Compile(C_PROJECT, "Inno.Core.Probe", C_SOURCE);
        fixture.WriteSource(C_PROJECT, C_SOURCE);
        Assert.DoesNotContain(
            "inheritdoc requires a documented overridden or implemented contract",
            fixture.Run("--source-only"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "inheritdoc requires a documented overridden or implemented contract",
            fixture.Run("--metadata-only", "--api-project", C_PROJECT + "/Inno.Core.Probe.csproj"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AdditionalFileOfAPartialTypeDoesNotRepeatTheTypeDocumentation()
    {
        using var fixture = new SymbolFixture();
        const string C_PROJECT = "src/foundation/core/Inno.Core.Probe";
        const string C_PART = """
            namespace Inno.Core.Probe;

            public sealed partial class Probe
            {
                private int Read() => 1;
            }

            """;
        Directory.CreateDirectory(fixture.PathFor(C_PROJECT));
        File.WriteAllText(Path.Combine(fixture.PathFor(C_PROJECT), "Probe.Reading.cs"), C_PART);
        fixture.WriteSource(C_PROJECT, C_PART);
        string output = fixture.Run("--source-only");
        Assert.Contains(
            C_PROJECT + "/Probe.cs:3: public or protected declaration is missing explicit XML documentation.",
            output,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(C_PROJECT + "/Probe.Reading.cs:3: public or protected declaration", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ChangedSourceSelectionLimitsStyleAndDocumentationRulesToTheListedSources()
    {
        using var fixture = new SymbolFixture();
        const string C_PROJECT = "src/foundation/core/Inno.Core.Probe";
        Directory.CreateDirectory(fixture.PathFor(C_PROJECT));
        fixture.WriteSource(C_PROJECT, "namespace Inno.Core.Probe;\n\npublic sealed class Probe { }\n");
        File.WriteAllText(
            Path.Combine(fixture.PathFor(C_PROJECT), "Other.cs"),
            "namespace Inno.Core.Probe;\n\npublic sealed class Other { }\n"
        );
        string paths = fixture.PathFor("changed.txt");
        File.WriteAllText(paths, C_PROJECT + "/Probe.cs\n");

        string selected = fixture.Run("--source-only", "--paths-from", paths);
        Assert.Contains(C_PROJECT + "/Probe.cs:3: B-07:", selected, StringComparison.Ordinal);
        Assert.Contains(C_PROJECT + "/Probe.cs:3: public or protected declaration", selected, StringComparison.Ordinal);
        Assert.DoesNotContain(C_PROJECT + "/Other.cs", selected, StringComparison.Ordinal);
        Assert.Contains("covered 1 changed source(s)", selected, StringComparison.Ordinal);

        string complete = fixture.Run("--source-only");
        Assert.Contains(C_PROJECT + "/Other.cs:3: B-07:", complete, StringComparison.Ordinal);
        Assert.Contains(C_PROJECT + "/Other.cs:3: public or protected declaration", complete, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => fixture.Run("--paths-from", paths));
    }

    [Fact]
    public void InheritedDocumentationUsesTheOwningProjectInsteadOfACopiedDependency()
    {
        using var fixture = new SymbolFixture();
        const string C_CONTRACT_PROJECT = "src/foundation/core/Inno.Core.Contract";
        const string C_CONSUMER_PROJECT = "src/editor/framework/Inno.Editor.Probe";
        string contract = fixture.Compile(C_CONTRACT_PROJECT, "Inno.Core.Contract", """
            namespace Inno.Core.Contract;
            public interface IContract
            {
                /// <summary>
                /// Reads the current value supplied by the implementation.
                /// </summary>
                /// <returns>
                /// The current value without changing the provider.
                /// </returns>
                int Read();
            }
            """);
        string source = """
            namespace Inno.Editor.Probe;
            public class Probe : Inno.Core.Contract.IContract
            {
                /// <inheritdoc />
                public int Read() => 1;
            }
            """;
        string consumer = fixture.Compile(C_CONSUMER_PROJECT, "Inno.Editor.Probe", source, contract);
        fixture.WriteSource(C_CONSUMER_PROJECT, source);
        string copied = Path.Combine(Path.GetDirectoryName(consumer)!, Path.GetFileName(contract));
        File.Copy(contract, copied);
        File.WriteAllText(Path.ChangeExtension(copied, ".xml"), "<doc><members /></doc>");

        Assert.DoesNotContain(
            "inheritdoc requires a documented overridden or implemented contract",
            fixture.Run(),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("src/services/platform/Inno.Platform", true)]
    [InlineData("src/adapters/platform/Inno.Adapter.Platform", false)]
    public void NativeSurfaceAbiRemainsInsideAdapterBoundary(
        string relative,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        fixture.Compile(relative, Path.GetFileName(relative), "internal class Probe { }");
        fixture.WriteSource(relative, "internal class Probe { PlatformNativeHandles value; }");
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("native surface ABI belongs to platform adapters", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("implementation", true)]
    [InlineData("override", true)]
    [InlineData("chain", true)]
    [InlineData("standalone", false)]
    [InlineData("wrong-cref", false)]
    [InlineData("missing-summary", false)]
    [InlineData("missing-parameter", false)]
    [InlineData("missing-returns", false)]
    public void InheritedDocumentationRequiresACompleteImplementedContract(
        string scenario,
        bool accepted
    ) {
        using var fixture = new SymbolFixture();
        string summary = scenario == "missing-summary" ? string.Empty : """
            /// <summary>
            /// Combines two values using the implementation's operation.
            /// </summary>
            """;
        string right = scenario == "missing-parameter" ? string.Empty : """
            /// <param name="right">
            /// The second value supplied to the operation.
            /// </param>
            """;
        string returns = scenario == "missing-returns" ? string.Empty : """
            /// <returns>
            /// The combined value produced by the operation.
            /// </returns>
            """;
        string contract = summary + "\n" + """
            /// <param name="left">
            /// The first value supplied to the operation.
            /// </param>
            """ + "\n" + right + "\n" + returns + "\n";
        string source;
        if (scenario is "override" or "chain")
        {
            source = "namespace Inno.Editor.Probe; public class Base {\n" + contract
                     + "public virtual int Combine(int left, int right) => left + right; }\n";
            if (scenario == "chain")
            {
                source += "public class Middle : Base {\n/// <inheritdoc />\n"
                          + "public override int Combine(int left, int right) => base.Combine(left, right); }\n";
            }
            source += "public class Probe : " + (scenario == "chain" ? "Middle" : "Base")
                      + " {\n/// <inheritdoc />\npublic override int Combine(int left, int right) => left + right; }";
        }
        else
        {
            source = "namespace Inno.Editor.Probe; public interface IContract {\n" + contract
                     + "int Combine(int left, int right); }\npublic class Probe"
                     + (scenario == "standalone" ? string.Empty : " : IContract") + " {\n"
                     + (scenario == "wrong-cref" ? "/// <inheritdoc cref=\"string.ToString()\" />\n" : "/// <inheritdoc />\n")
                     + "public int Combine(int left, int right) => left + right; }";
        }
        string relative = "src/editor/framework/Inno.Editor.Probe";
        fixture.Compile(relative, "Inno.Editor.Probe", source);
        fixture.WriteSource(relative, source);

        string output = fixture.Run();
        Assert.Equal(
            !accepted,
            output.Contains(
                "inheritdoc requires a documented overridden or implemented contract",
                StringComparison.Ordinal
            )
        );
    }

    [Theory]
    [InlineData("public enum InputBackend { BuiltIn }", true)]
    [InlineData("public readonly record struct InputBackendID(string value);", false)]
    public void ReplaceableBackendContractsUseOpenIdentifiers(
        string declaration,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        fixture.Compile(
            "src/adapters/input/Inno.Adapter.Input",
            "Inno.Adapter.Input",
            "namespace Inno.Adapter.Input; " + declaration
        );
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("replaceable backend selections require open IDs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public class Probe { public Raw value; }", true)]
    [InlineData("public class Probe { public Raw value { get; set; } }", true)]
    [InlineData("public class Probe { protected Raw Read() => default; }", true)]
    [InlineData("public class Probe { protected internal void Write(Raw value) { } }", true)]
    [InlineData("public class Probe { public event Action<Raw> Changed { add { } remove { } } }", true)]
    [InlineData("public delegate Raw Probe(Raw input);", true)]
    [InlineData("public class Probe : Inno.Native.MiniAudio.MaBase { }", true)]
    [InlineData("public class Probe : Inno.Native.MiniAudio.IMaBackend { }", true)]
    [InlineData("public class Probe<T> where T : Inno.Native.MiniAudio.IMaBackend { }", true)]
    [InlineData("public class Probe { public void Read<T>() where T : Inno.Native.MiniAudio.IMaBackend { } }", true)]
    [InlineData("public class Probe { protected class Nested { public Raw value; } }", true)]
    [InlineData("public class Probe { public Raw[] Read() => null; }", true)]
    [InlineData("public class Probe { public Task<IReadOnlyList<Raw[]>> Read() => null; }", true)]
    [InlineData("public class Probe { public (int count, Raw value) Read() => default; }", true)]
    [InlineData("public unsafe class Probe { public Raw* pointer; }", true)]
    [InlineData("public unsafe class Probe { public delegate* unmanaged<Raw, int> callback; }", true)]
    [InlineData("public unsafe class Probe { public delegate* unmanaged<int, Raw> callback; }", true)]
    [InlineData("public class Outer<T> { public class Inner { } } public class Probe { public Outer<Raw>.Inner value; }", true)]
    [InlineData("public class Probe { private Raw value; }", false)]
    [InlineData("public class Probe { private protected Raw Read() => default; }", false)]
    [InlineData("internal class Probe { public Raw value; }", false)]
    [InlineData("public class Probe { private class Nested { public Raw value; } }", false)]
    [InlineData("public class Probe { public int Read() => 0; }", false)]
    public void SymbolAuditFollowsPublicShapesAndRespectsEffectiveAccessibility(
        string declaration,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string native = fixture.Compile("backends/MiniAudio/native/Inno.Native.MiniAudio", "Inno.Native.MiniAudio", """
            namespace Inno.Native.MiniAudio;
            public struct MaEngine { public int value; }
            public class MaBase { }
            public interface IMaBackend { }
            """);
        fixture.Compile(
            "src/services/audio/Inno.Audio",
            "Inno.Audio",
            """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Raw = Inno.Native.MiniAudio.MaEngine;
            namespace Inno.Audio;
            """ + declaration,
            native
        );

        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("exposes native symbol", StringComparison.Ordinal));
        Assert.DoesNotContain("output is missing", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Inno.Native.Bgfx")]
    [InlineData("Inno.Native.Sdl3")]
    [InlineData("Inno.Native.MiniAudio")]
    public void NativePolicyUsesAssemblyIdentityRatherThanSourceTypeNames(string assemblyName)
    {
        using var fixture = new SymbolFixture();
        string native = fixture.Compile(
            "backends/" + assemblyName["Inno.Native.".Length..] + "/native/" + assemblyName,
            assemblyName,
            "namespace Renamed; public struct NeutralLookingName { public int value; }"
        );
        fixture.Compile(
            "src/services/audio/Inno.Audio",
            "Inno.Audio",
            "namespace Inno.Audio; public class Probe { public Renamed.NeutralLookingName value; }",
            native
        );
        Assert.Contains("exposes native symbol Renamed.NeutralLookingName", fixture.Run(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Inno.Shell", "Inno.Adapter.Audio.MiniAudio", true)]
    [InlineData("Inno.Player", "Inno.Adapter.Rendering.Bgfx", true)]
    [InlineData("Inno.Editor.Hosting", "Inno.Adapter.Platform.Sdl3", true)]
    [InlineData("Inno.Shell", "Inno.Adapter.Audio", false)]
    public void CompositionOnlyExposesNeutralAdapterContracts(
        string owner,
        string adapter,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string implementation = fixture.Compile(
            "src/adapters/audio/" + adapter,
            adapter,
            "namespace Backend; public class Device { }"
        );
        fixture.Compile(
            "src/composition/" + owner,
            owner,
            "namespace Product; public class Probe { public Backend.Device device; }",
            implementation
        );
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("exposes concrete adapter", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("internal class Probe { public Value value; }", true, false)]
    [InlineData("public class Probe { public Value value; }", true, true)]
    [InlineData("public class Probe { protected Value Read() => null; }", true, true)]
    [InlineData("public class Probe { public Value value; }", false, false)]
    public void EditorPublicReferencePolicyFollowsCompiledVisibility(
        string declaration,
        bool privateReference,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string dependency = fixture.Compile(
            "src/foundation/core/Inno.Core.Values",
            "Inno.Core.Values",
            "namespace Values; public class Value { }"
        );
        fixture.Compile(
            "src/editor/framework/Inno.Editor.Probe",
            "Inno.Editor.Probe",
            "using Values; namespace Inno.Editor.Probe; " + declaration,
            dependency
        );
        fixture.AddReference(
            "src/editor/framework/Inno.Editor.Probe/Inno.Editor.Probe.csproj",
            "src/foundation/core/Inno.Core.Values/Inno.Core.Values.csproj",
            privateReference
        );
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("declare a direct public ProjectReference", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("src/services/audio/Inno.Audio", true)]
    [InlineData("backends/Sdl3/runtime/Inno.Adapter.Platform.Sdl3", false)]
    [InlineData("backends/ImGui/runtime/Inno.Adapter.Presentation.ImGui.Sdl3", false)]
    [InlineData("backends/Sdl3/build/Inno.Build.Toolchains.Sdl3", false)]
    public void SdlReferencesAreLimitedToTheActualPlatformAndPresentationOwners(
        string relative,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string native = fixture.Compile("backends/Sdl3/native/Inno.Native.Sdl3", "Inno.Native.Sdl3", "public struct Raw { }");
        string projectName = Path.GetFileName(relative);
        fixture.Compile(relative, projectName, "internal class Probe { private Raw value; }", native);
        fixture.AddReference(
            relative + "/" + projectName + ".csproj",
            "backends/Sdl3/native/Inno.Native.Sdl3/Inno.Native.Sdl3.csproj",
            true
        );
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("SDL3 native code is restricted", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EditorImplementationReferencesRequireCompilePrivacy(
        bool privateReference,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string dependency = fixture.Compile(
            "src/foundation/core/Inno.Core.Values",
            "Inno.Core.Values",
            "namespace Values; public class Value { }"
        );
        string relative = "src/editor/framework/Inno.Editor.Probe";
        fixture.Compile(
            relative,
            "Inno.Editor.Probe",
            "using Values; namespace Inno.Editor.Probe; public class Probe { private Value value; }",
            dependency
        );
        fixture.AddReference(
            relative + "/Inno.Editor.Probe.csproj",
            "src/foundation/core/Inno.Core.Values/Inno.Core.Values.csproj",
            privateReference
        );
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("is an implementation dependency", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void EditorReferenceGroupsKeepImplementationBeforePublicApi(
        int layout,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string hidden = fixture.Compile(
            "src/foundation/core/Inno.Core.Hidden",
            "Inno.Core.Hidden",
            "namespace Hidden; public class Value { }"
        );
        string visible = fixture.Compile(
            "src/foundation/core/Inno.Core.Visible",
            "Inno.Core.Visible",
            "namespace Visible; public class Value { }"
        );
        string relative = "src/editor/framework/Inno.Editor.Probe";
        fixture.Compile(
            relative,
            "Inno.Editor.Probe",
            "namespace Inno.Editor.Probe; public class Probe { private Hidden.Value hidden; public Visible.Value visible; }",
            hidden,
            visible
        );
        string owner = relative + "/Inno.Editor.Probe.csproj";
        if (layout == 1)
        {
            fixture.AddReference(owner, "src/foundation/core/Inno.Core.Visible/Inno.Core.Visible.csproj", false);
            fixture.AddReference(owner, "src/foundation/core/Inno.Core.Hidden/Inno.Core.Hidden.csproj", true);
        }
        else
        {
            fixture.AddReference(owner, "src/foundation/core/Inno.Core.Hidden/Inno.Core.Hidden.csproj", true);
            fixture.AddReference(owner, "src/foundation/core/Inno.Core.Visible/Inno.Core.Visible.csproj", false);
            if (layout == 2)
            {
                string path = fixture.PathFor(owner);
                XDocument document = XDocument.Load(path);
                XElement[] groups = document.Root!.Elements("ItemGroup").ToArray();
                groups[0].Add(groups[1].Elements().ToArray());
                groups[1].Remove();
                document.Save(path);
            }
        }
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("one implementation group followed by one public API group", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("System.IO.File.ReadAllBytes(\"payload\");", true)]
    [InlineData("System.IO.Directory.CreateDirectory(\"cache\");", true)]
    [InlineData("new System.IO.FileStream(\"payload\", System.IO.FileMode.Open);", true)]
    [InlineData("throw new System.IO.InvalidDataException(\"Invalid payload\");", false)]
    [InlineData("new System.IO.MemoryStream(new byte[] { 1 });", false)]
    public void SharedContentIOChecksResolvedSymbolsInsteadOfIONamespaceText(
        string operation,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        const string C_RELATIVE = "src/content/deployment/Inno.Content";
        string source = "internal class Probe { void Read() { " + operation + " } }";
        fixture.Compile(C_RELATIVE, "Inno.Content", source);
        fixture.WriteSource(C_RELATIVE, source);
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("shared content owners must receive reading contracts", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("class Probe { void Run(SceneEdits edits, object target) => edits.DeleteGameObject(target); }", true)]
    [InlineData("class Probe { void Run(Edits edits, object target) => edits.DeleteGameObject(target); }", true)]
    [InlineData("class Probe { void Run(object target) => Services.Edits().SetGameObjectActive(target, false); }", true)]
    [InlineData("class Probe { System.Action<object> Run(SceneEdits edits) => edits.DeleteGameObject; }", true)]
    [InlineData("class Probe { void Run(IEditorHistory history) => history.Undo(); }", true)]
    [InlineData("class Probe { void Run(LiveHistory history) => history.Undo(); }", true)]
    [InlineData("class Probe { bool Run(SceneEdits edits, object target) => edits.CanEdit(target); }", false)]
    [InlineData("class Probe : EditorAction { void Run(SceneEdits edits, object target) => edits.DeleteGameObject(target); }", false)]
    [InlineData("class Probe : EditorDrop { void Run(IEditorHistory history) => history.Redo(); }", false)]
    [InlineData(
        "sealed class Owner(IEditorHistory inner) : IEditorHistory { void IEditorHistory.Undo() => inner.Undo(); public void Redo() { } }",
        false
    )]
    [InlineData(
        "sealed class Owner(IEditorHistory inner) : IEditorHistory { public void Undo() { } public void Redo() { } void Run() => inner.Undo(); }",
        true
    )]
    public void PresentationMutationChecksResolvedWriterSymbolsOutsideFormalHandlers(
        string declaration,
        bool rejected
    ) {
        using var fixture = new SymbolFixture();
        string interactions = fixture.Compile(
            "src/editor/framework/Inno.Editor.Interactions",
            "Inno.Editor.Interactions",
            """
            namespace Inno.Editor.Interactions;
            public abstract class EditorAction { }
            public abstract class EditorDrop { }
            public interface IEditorHistory { void Undo(); void Redo(); }
            """
        );
        string scene = fixture.Compile(
            "src/editor/features/Inno.Editor.Scene",
            "Inno.Editor.Scene",
            """
            namespace Inno.Editor.Scene;
            public sealed class SceneEdits
            {
                public bool CanEdit(object target) => true;
                public void DeleteGameObject(object target) { }
                public void SetGameObjectActive(object target, bool active) { }
            }
            """
        );
        const string C_PANEL = "src/editor/panels/Inno.Editor.Panel.Probe";
        string source = """
            using Inno.Editor.Interactions;
            using Inno.Editor.Scene;
            using Edits = Inno.Editor.Scene.SceneEdits;
            namespace Inno.Editor.Panel.Probe;
            static class Services { internal static SceneEdits Edits() => new(); }
            sealed class LiveHistory : IEditorHistory { public void Undo() { } public void Redo() { } }

            """ + declaration;
        fixture.Compile(C_PANEL, "Inno.Editor.Panel.Probe", source, interactions, scene);
        fixture.AddReference(
            C_PANEL + "/Inno.Editor.Panel.Probe.csproj",
            "src/editor/framework/Inno.Editor.Interactions/Inno.Editor.Interactions.csproj",
            privateReference: false
        );
        fixture.AddReference(
            C_PANEL + "/Inno.Editor.Panel.Probe.csproj",
            "src/editor/features/Inno.Editor.Scene/Inno.Editor.Scene.csproj",
            privateReference: false
        );
        fixture.WriteSource(C_PANEL, source);
        string output = fixture.Run();
        Assert.Equal(rejected, output.Contains("presentation cannot call", StringComparison.Ordinal));
    }

    private sealed class SymbolFixture : IDisposable
    {
        private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoArchitectureSymbolTests", Guid.NewGuid().ToString("N"));

        internal SymbolFixture()
        {
            foreach (string folder in new[] { "src", "native", "build", "tools", "tests" })
            {
                Directory.CreateDirectory(Path.Combine(m_root, folder));
            }
            File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Global
                EndGlobal
                """);
        }

        public void Dispose()
        {
            if (Directory.Exists(m_root))
            {
                Directory.Delete(m_root, recursive: true);
            }
        }

        internal string Compile(
            string relative,
            string assemblyName,
            string source,
            params string[] dependencies
        ) {
            string directory = Path.Combine(m_root, relative);
            string output = Path.Combine(directory, "bin", "Debug", "net10.0", assemblyName + ".dll");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            new XDocument(
                new XElement(
                    "Project",
                    new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                    new XElement("PropertyGroup", new XElement("TargetFramework", "net10.0"))
                )
            )
                .Save(Path.Combine(directory, assemblyName + ".csproj"));
            string[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
            MetadataReference[] references = platform.Concat(dependencies)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToArray();
            CSharpCompilation compilation = CSharpCompilation.Create(
                assemblyName,
                [CSharpSyntaxTree.ParseText(source)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)
            );
            EmitResult result = compilation.Emit(output, xmlDocumentationPath: Path.ChangeExtension(output, ".xml"));
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return output;
        }

        internal void AddReference(
            string owner,
            string target,
            bool privateReference
        ) {
            string path = Path.Combine(m_root, owner);
            XDocument document = XDocument.Load(path);
            var reference = new XElement(
                "ProjectReference",
                new XAttribute(
                    "Include",
                    Path.GetRelativePath(Path.GetDirectoryName(path)!, Path.Combine(m_root, target))
                )
            );
            if (privateReference)
            {
                reference.Add(new XAttribute("PrivateAssets", "compile"));
            }
            document.Root!.Add(new XElement("ItemGroup", reference));
            document.Save(path);
        }

        internal void WriteSource(
            string relative,
            string source
        ) => File.WriteAllText(Path.Combine(m_root, relative, "Probe.cs"), source);

        internal string PathFor(string relative) => Path.Combine(m_root, relative);

        internal string Run(params string[] arguments)
        {
            (int exitCode, string output) = ArchitectureCommandFixture.Run(m_root, arguments);
            // These fixtures deliberately omit the complete product composition.
            Assert.Equal(1, exitCode);
            return output;
        }
    }
}
