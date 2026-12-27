using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;
using Inno.Testing.Bgfx;

namespace Inno.Build.Toolchains.Bgfx.Native.Tests;

public sealed class BgfxToolchainTests : IDisposable
{
    private static readonly byte[] KTX_IDENTIFIER =
    [
        0xAB, 0x4B, 0x54, 0x58, 0x20, 0x31,
        0x31, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A
    ];

    private readonly ShaderProfileFixture m_profiles = new();

    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();

    private readonly string m_root = Path.Combine(
        Path.GetTempPath(),
        "InnoBgfxToolchainTests",
        Guid.NewGuid().ToString("N")
    );

    public BgfxToolchainTests()
    {
        Directory.CreateDirectory(m_root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SupportedOSPlatform("windows")]
    public async Task BrowserAndDirect3DProfilesCompileTheCommonGraphOnWindows(bool browser)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var modules = new ModuleHost(new ModuleHostOptions()
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderNodeCompilerRegistry).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        using var nodes = new ShaderNodeCompilerRegistry(types);
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(serialization, SerializationContext.empty);
        ShaderGraphProgramResult program = new ShaderGraphProgramCompiler(nodes).Lower(
            graph,
            "bgfx",
            new Dictionary<GraphNodeID, ShaderSourceModuleAnalysis>(),
            serialization,
            SerializationContext.empty
        );
        var compiler = new ShaderCompiler(new BgfxShadercToolchain(browser ? ShaderProfileFixture.browser : m_profiles.windows));

        ShaderCompilationResult result = await compiler.CompileAsync(
            m_shaderGraphDocument.ReadDefinition(graph, serialization, SerializationContext.empty),
            program,
            compiler.CreateTarget(
                ShaderProfileFixture.CreateCapabilities(
                    browser ? GraphicsApi.openGLES : GraphicsApi.direct3D11,
                    GraphicsCapability.None
                )
            ),
            RenderShaderVariant.empty,
            serialization,
            SerializationContext.empty
        );

        Assert.True(
            result.succeeded,
            string.Join(
                Environment.NewLine,
                result.diagnostics.Select(static diagnostic => $"{diagnostic.code}: {diagnostic.message}")
            )
        );
        Assert.Single(result.artifact!.passes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    public async Task GlslReflectionPreservesUsedBindingsAndRemovesOptimizedBindings(bool browser)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        GraphicsApi backend = browser ? GraphicsApi.openGLES : GraphicsApi.openGL;
        var builder = new ShaderIrBuilder();
        ShaderSourceType colorType = ShaderSourceType.Atomic("float4");
        ShaderIrValue color = builder.Input("used-tint", colorType);
        _ = builder.Input("unused-tint", colorType);
        ShaderSourceType textureType = ShaderSourceType.Atomic("sampled-texture2d");
        ShaderIrValue texture = builder.Input("sampled", textureType);
        ShaderIrValue coordinate = builder.Construct(
            ShaderSourceType.Atomic("float2"),
            [builder.Constant(0.5f), builder.Constant(0.5f)]
        );
        ShaderIrValue output = builder.Binary(ShaderIrOperation.Multiply, color, builder.Sample(texture, coordinate));
        var stage = new ShaderIrStage(
            ShaderStage.Fragment,
            builder.Build(new Dictionary<string, ShaderIrValue> { ["color"] = output }),
            [
                new ShaderIrStageInput("used-tint", colorType, ShaderIrInputKind.Uniform),
                new ShaderIrStageInput("unused-tint", colorType, ShaderIrInputKind.Uniform),
                new ShaderIrStageInput("sampled", textureType, ShaderIrInputKind.SampledTexture)
            ],
            [new ShaderIrStageOutput("color", ShaderIrOutputKind.Color)]
        );
        BgfxShaderTargetProfile platform = backend == GraphicsApi.openGLES
                                           ? ShaderProfileFixture.browser
                                           : OperatingSystem.IsWindows()
                                             ? m_profiles.windows
                                             : m_profiles.mac;
        var compiler = new ShaderCompiler(new BgfxShadercToolchain(platform));

        ShaderStageToolResult result = await compiler.CompileAsync(
            stage,
            compiler.CreateTarget(ShaderProfileFixture.CreateCapabilities(backend, GraphicsCapability.None))
        );

        Assert.True(
            result.succeeded,
            string.Join(
                Environment.NewLine,
                result.diagnostics.Select(static diagnostic => $"{diagnostic.code}: {diagnostic.message}")
            )
        );
        Assert.Equal(new[] { "sampled", "used-tint" }, result.bindings.Select(static binding => binding.id).Order().ToArray());
        Dictionary<string, byte> uniforms = ReadBinaryUniformTypes(result.bytes.Span);
        Assert.Equal(2, uniforms.Count);
        Assert.Equal(0, uniforms[result.bindings.Single(static binding => binding.id == "sampled").nativeName]);
        Assert.Equal(2, uniforms[result.bindings.Single(static binding => binding.id == "used-tint").nativeName]);
    }

    [Fact]
    public async Task TextureCompilerProducesValidatedPortableContainer()
    {
        string sourcePath = Path.Combine(m_root, "checker.tga");
        File.WriteAllBytes(sourcePath, CreateTga());

        string cache = Path.Combine(m_root, "Textures");

        async Task<byte[]> CompileAsync(TextureColorSpace colorSpace)
        {
            using FileStream source = File.OpenRead(sourcePath);
            return await new BgfxTextureTargetCompiler(new ToolRunner { artifactCacheDirectory = cache })
                .CompileKtxAsync(source, colorSpace);
        }

        byte[] artifact = await CompileAsync(TextureColorSpace.Srgb);

        Assert.True(artifact.Length > KTX_IDENTIFIER.Length);
        Assert.Equal(KTX_IDENTIFIER, artifact[..KTX_IDENTIFIER.Length]);
        Assert.Equal(artifact, await CompileAsync(TextureColorSpace.Srgb));
        _ = Assert.Single(Directory.GetFiles(cache));
        _ = await CompileAsync(TextureColorSpace.Linear);
        Assert.Equal(2, Directory.GetFiles(cache).Length);
    }

    /// <summary>
    /// Compiles sparse color outputs through the real desktop and WebGL shader toolchains.
    /// </summary>
    /// <param name="browser">
    /// Selects ESSL instead of the desktop GLSL profile.
    /// </param>
    /// <returns>
    /// An operation that completes after validating the compiled output declarations.
    /// </returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    public async Task GlslFragmentOutputsPreserveSparseAttachmentLocations(bool browser)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        GraphicsApi backend = browser ? GraphicsApi.openGLES : GraphicsApi.openGL;
        BgfxShaderTargetProfile platform = browser
                                           ? ShaderProfileFixture.browser
                                           : OperatingSystem.IsWindows() ? m_profiles.windows : m_profiles.mac;
        var builder = new ShaderIrBuilder();
        ShaderIrValue color = builder.Construct(
            ShaderSourceType.Atomic("float4"),
            [builder.Constant(0.25f), builder.Constant(0.5f), builder.Constant(0.75f), builder.Constant(1f)]
        );
        var stage = new ShaderIrStage(
            ShaderStage.Fragment,
            builder.Build(new Dictionary<string, ShaderIrValue> { ["first"] = color, ["third"] = color }),
            [],
            [
                new ShaderIrStageOutput("first", ShaderIrOutputKind.Color, location: 0),
                new ShaderIrStageOutput("third", ShaderIrOutputKind.Color, location: 2)
            ]
        );
        var compiler = new ShaderCompiler(new BgfxShadercToolchain(platform));

        ShaderStageToolResult result = await compiler.CompileAsync(
            stage,
            compiler.CreateTarget(ShaderProfileFixture.CreateCapabilities(backend, GraphicsCapability.None))
        );

        Assert.True(
            result.succeeded,
            string.Join(
                Environment.NewLine,
                result.diagnostics.Select(static diagnostic => $"{diagnostic.code}: {diagnostic.message}")
            )
        );
        string glsl = Encoding.UTF8.GetString(result.bytes.Span);
        if (browser)
        {
            Assert.Contains("bgfx_FragData[0]", glsl);
            Assert.Contains("bgfx_FragData[2]", glsl);
        }
        else
        {
            Assert.Contains("layout(location = 0) out vec4 inno_fragment_color_0", glsl);
            Assert.Contains("layout(location = 2) out vec4 inno_fragment_color_2", glsl);
            Assert.DoesNotContain("gl_FragData", glsl);
        }
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    public async Task ShaderStageCacheReusesVerifiedBinariesAcrossToolchains()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        var builder = new ShaderIrBuilder();
        ShaderSourceType colorType = ShaderSourceType.Atomic("float4");
        var stage = new ShaderIrStage(
            ShaderStage.Fragment,
            builder.Build(new Dictionary<string, ShaderIrValue> { ["color"] = builder.Input("tint", colorType) }),
            [new ShaderIrStageInput("tint", colorType, ShaderIrInputKind.Uniform)],
            [new ShaderIrStageOutput("color", ShaderIrOutputKind.Color)]
        );
        BgfxShaderTargetProfile platform = OperatingSystem.IsWindows() ? m_profiles.windows : m_profiles.mac;
        string cache = Path.Combine(m_root, "ShaderStages");

        async Task<byte[]> CompileAsync()
        {
            var compiler = new ShaderCompiler(
                new BgfxShadercToolchain(platform, new ToolRunner { artifactCacheDirectory = cache })
            );
            ShaderStageToolResult result = await compiler.CompileAsync(
                stage,
                compiler.CreateTarget(ShaderProfileFixture.CreateCapabilities(GraphicsApi.openGL, GraphicsCapability.None))
            );
            Assert.True(result.succeeded);
            return result.bytes.ToArray();
        }

        byte[] compiled = await CompileAsync();
        string entry = Assert.Single(Directory.GetFiles(cache));
        DateTime published = File.GetLastWriteTimeUtc(entry);

        Assert.Equal(compiled, await CompileAsync());
        Assert.Equal(entry, Assert.Single(Directory.GetFiles(cache)));
        Assert.True(File.GetLastWriteTimeUtc(entry) >= published);

        byte[] retained = File.ReadAllBytes(entry);
        File.WriteAllBytes(entry, retained[..^1]);
        Assert.Equal(compiled, await CompileAsync());
        Assert.Equal(retained, File.ReadAllBytes(Assert.Single(Directory.GetFiles(cache))));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private static Dictionary<string, byte> ReadBinaryUniformTypes(ReadOnlySpan<byte> binary)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(binary[12..]);
        int offset = 14;
        var types = new Dictionary<string, byte>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            int nameLength = binary[offset++];
            string name = Encoding.UTF8.GetString(binary.Slice(offset, nameLength));
            offset += nameLength;
            types.Add(name, binary[offset]);
            offset += 10;
        }
        return types;
    }

    private static byte[] CreateTga()
    {
        var bytes = new byte[18 + (2 * 2 * 4)];
        bytes[2] = 2;
        bytes[12] = 2;
        bytes[14] = 2;
        bytes[16] = 32;
        bytes[17] = 0x28;

        ReadOnlySpan<byte> pixels =
        [
            0x00, 0x00, 0xFF, 0xFF,
            0x00, 0xFF, 0x00, 0xFF,
            0xFF, 0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF
        ];
        pixels.CopyTo(bytes.AsSpan(18));
        return bytes;
    }
}
