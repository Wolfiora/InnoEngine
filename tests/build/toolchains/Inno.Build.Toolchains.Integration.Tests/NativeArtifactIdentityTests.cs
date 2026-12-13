using System;
using System.IO;
using Xunit;
using Inno.Build.Toolchains;

namespace Inno.Build.Toolchains.Integration.Tests;

public sealed class NativeArtifactIdentityTests : IDisposable
{
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();
    private readonly NativeBindingGenerationDescriptor.Store m_nativeBindingGenerationDescriptorStore = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeBuildRecipe.Factory m_nativeBuildRecipeFactory = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoNativeArtifactTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PythonBytecodeIsDerivedWhileSourceAndExplicitCompilerInputsRemainVerified()
    {
        string script = Write("sdk/compiler.py", "print('one')");
        string compiler = Write("sdk/bin/clang", "compiler-one");
        NativeBuildInput[] inputs =
        [
            new NativeBuildInput("sdk", Path.GetDirectoryName(script)!),
            new NativeBuildInput("sdk/bin", Path.GetDirectoryName(compiler)!)
        ];
        string original = m_nativeBuildFingerprint.Create(["wasm32"], inputs);
        Write("sdk/__pycache__/compiler.cpython-311.pyc", "derived-bytecode");
        Assert.Equal(original, m_nativeBuildFingerprint.Create(["wasm32"], inputs));
        File.WriteAllText(script, "print('two')");
        Assert.NotEqual(original, m_nativeBuildFingerprint.Create(["wasm32"], inputs));
        File.WriteAllText(script, "print('one')");
        File.WriteAllText(compiler, "compiler-two");
        Assert.NotEqual(original, m_nativeBuildFingerprint.Create(["wasm32"], inputs));
    }

    [Fact]
    public void MultipurposeRecipeOwnerIncludesOnlyItsDeclaredImplementationClosure()
    {
        Write("InnoEngine.sln", "fixture");
        string project = Write("platforms/Fixture/Inno.Build.Fixture.csproj", "<Project />");
        string builder = Write("platforms/Fixture/NativeBuilder.cs", "builder");
        string packaging = Write("platforms/Fixture/Packaging.cs", "packaging");
        var owner = new NativeComponentDescriptor(
            "fixture",
            Path.GetRelativePath(m_root, project),
            Path.GetRelativePath(m_root, project)
        );
        NativeBuildContext context = new NativeBuildContext(m_root, "release").WithComponentOptions(
            owner,
            new NativeComponentBuildOptions(NativeLibraryKind.Shared)
        );
        NativeBuildRecipe recipe = m_nativeBuildRecipeFactory.CreateForComponent(
            context,
            owner,
            "fixture",
            "fixture-target",
            [],
            [],
            [builder]
        );
        foreach (NativeBuildInput input in recipe.inputs)
        {
            if (!File.Exists(input.physicalPath) && !Directory.Exists(input.physicalPath))
            {
                Write(Path.GetRelativePath(m_root, input.physicalPath), "common executor");
            }
        }
        string identity = m_nativeBuildFingerprint.Create(recipe.declarations, recipe.inputs);
        File.WriteAllText(packaging, "unrelated packaging changed");
        Assert.Equal(identity, m_nativeBuildFingerprint.Create(recipe.declarations, recipe.inputs));
        File.WriteAllText(builder, "native recipe changed");
        Assert.NotEqual(identity, m_nativeBuildFingerprint.Create(recipe.declarations, recipe.inputs));
    }

    [Fact]
    public void FingerprintPreservesDeclarationOrderAndChangesForSourceOrSdkIdentity()
    {
        string header = Write("include/api.h", "int sample(void);");
        string compiler = Write("tools/clang", "compiler");
        string first = m_nativeBuildFingerprint.Create(
            ["sdk-a", "wasm32"],
            [new NativeBuildInput("include/api.h", header), new NativeBuildInput("tools/clang", compiler)]
        );
        Assert.Equal(
            first,
            m_nativeBuildFingerprint.Create(
                ["sdk-a", "wasm32"],
                [
                    new NativeBuildInput("tools/clang", compiler),
                    new NativeBuildInput("include/api.h", header),
                    new NativeBuildInput("include/api.h", header)
                ]
            )
        );
        Assert.NotEqual(
            first,
            m_nativeBuildFingerprint.Create(
                ["sdk-b", "wasm32"],
                [new NativeBuildInput("include/api.h", header), new NativeBuildInput("tools/clang", compiler)]
            )
        );
        Assert.NotEqual(
            first,
            m_nativeBuildFingerprint.Create(
                ["wasm32", "sdk-a"],
                [new NativeBuildInput("include/api.h", header), new NativeBuildInput("tools/clang", compiler)]
            )
        );
        File.WriteAllText(header, "long sample(void);");
        Assert.NotEqual(
            first,
            m_nativeBuildFingerprint.Create(
                ["sdk-a", "wasm32"],
                [new NativeBuildInput("include/api.h", header), new NativeBuildInput("tools/clang", compiler)]
            )
        );
        Assert.Throws<ArgumentException>(() => new NativeBuildInput("include/api.h", "relative.h"));
    }

    [Fact]
    public void LogicalInputsCanMoveWithoutChangingIdentityAndSameTimestampTamperingInvalidatesIt()
    {
        string first = Write("checkout-a/include/api.h", "int one(void);");
        string relocated = Write("checkout-b/include/api.h", "int one(void);");
        string fingerprint = m_nativeBuildFingerprint.Create(["target"], [new NativeBuildInput("include/api.h", first)]);
        Assert.Equal(
            fingerprint,
            m_nativeBuildFingerprint.Create(["target"], [new NativeBuildInput("include/api.h", relocated)])
        );
        DateTime timestamp = File.GetLastWriteTimeUtc(relocated);
        long length = new FileInfo(relocated).Length;
        File.WriteAllText(relocated, "int two(void);");
        File.SetLastWriteTimeUtc(relocated, timestamp);
        Assert.Equal(length, new FileInfo(relocated).Length);
        Assert.NotEqual(
            fingerprint,
            m_nativeBuildFingerprint.Create(["target"], [new NativeBuildInput("include/api.h", relocated)])
        );
    }

    [Fact]
    public void ManifestChecksIdentityBytesAndTheCompleteOutputSet()
    {
        string source = Write("Generated/Bindings.cs", "generated");
        Write("Native/api.h", "bridge");
        m_buildArtifactManifest.Write(m_root, "identity", ["Generated", "Native"]);
        Assert.True(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated", "Native"]));
        Assert.False(m_buildArtifactManifest.IsComplete(m_root, "other", ["Generated", "Native"]));
        File.WriteAllText(source, "tampered");
        Assert.False(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated", "Native"]));
        File.WriteAllText(source, "generated");
        string extra = Write("Generated/Extra.cs", "extra");
        Assert.False(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated", "Native"]));
        File.Delete(extra);
        Assert.True(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated", "Native"]));
        File.Delete(source);
        Assert.False(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated", "Native"]));
    }

    [Fact]
    public void ManifestRejectsEscapingDirectoriesAndMalformedRecords()
    {
        Write("Generated/Bindings.cs", "generated");
        Assert.Throws<ArgumentException>(() => m_buildArtifactManifest.Write(m_root, "identity", [".."]));
        Write("generation-manifest.json", "{ broken");
        Assert.False(m_buildArtifactManifest.IsComplete(m_root, "identity", ["Generated"]));
    }

    [Fact]
    public void RequestDescriptorRejectsUnavailableOutputs()
    {
        string bindings = Write("Generated/Bindings.cs", "generated");
        string descriptor = Path.Combine(m_root, "request.json");
        new NativeBindingGenerationDescriptor
        {
            fingerprint = "identity",
            bindingsPath = bindings,
            nativeDirectory = string.Empty,
            usesRuntimeImports = false,
            artifactDirectory = string.Empty,
            artifactOwnerDirectory = string.Empty
        }.Write(descriptor);
        Assert.Equal(bindings, m_nativeBindingGenerationDescriptorStore.Load(descriptor).bindingsPath);
        File.Delete(bindings);
        Assert.Throws<InvalidDataException>(() => m_nativeBindingGenerationDescriptorStore.Load(descriptor));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private string Write(
        string relative,
        string contents
    ) {
        string path = Path.Combine(m_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }
}
