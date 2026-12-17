using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Testing.Source;

namespace Inno.Rendering.Runtime.Tests;

[Collection(nameof(RenderRuntimeFixture))]
public sealed class ShaderProgramPublicationTests : RenderRuntimeFixture
{
    private readonly RenderShaderArtifactCodec m_renderShaderArtifactCodec = new();

    [Fact]
    public void ExplicitArtifactScopesDoNotPublishIntoCanonicalMaterialCachesAndReleaseIndependently()
    {
        var material = new MaterialAsset { shader = PublicationShader("saved") };
        var provider = new PublicationProvider(m_serialization) { artifact = Publication("saved") };
        var device = new RecordingRenderDevice();
        var projectDiagnostics = new TestDiagnosticSink();
        var previewDiagnostics = new TestDiagnosticSink();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, projectDiagnostics, targetArtifacts: provider)
        );
        RenderShaderArtifact draft = Publication("draft");
        GraphicsPipelineHandle canonical = default;
        GraphicsPipelineHandle preview = default;
        Action<IRenderResourceService> inspect = resources =>
        {
            Assert.True(
                resources.TryResolveGraphicsMaterial(
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    null,
                    null,
                    out RenderMaterialPass? saved
                )
            );
            Assert.True(
                resources.TryResolveMaterialArtifact(
                    new RenderPersistentResourceID("preview/document"),
                    draft,
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    ShaderProgramKind.Raster,
                    null,
                    null,
                    previewDiagnostics,
                    out RenderMaterialPass? edited
                )
            );
            Assert.Equal("saved", saved!.definition.name);
            Assert.Equal("draft", edited!.definition.name);
            canonical = saved.graphicsPipeline;
            preview = edited.graphicsPipeline;
            Assert.NotEqual(canonical, preview);
            Assert.True(
                resources.TryResolveMaterialArtifact(
                    new RenderPersistentResourceID("preview/document"),
                    Publication("next-frame"),
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    ShaderProgramKind.Raster,
                    null,
                    null,
                    previewDiagnostics,
                    out RenderMaterialPass? sameFrame
                )
            );
            Assert.Equal(preview, sameFrame!.graphicsPipeline);
        };
        RunResourceFrame(runtime, inspect);
        Assert.Equal(1, provider.requests);
        runtime.resources.Release(new RenderPersistentResourceID("preview/document"));
        Assert.DoesNotContain(preview, device.destroyedPrograms);
        inspect = resources =>
        {
            Assert.True(
                resources.TryResolveGraphicsMaterial(
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    null,
                    null,
                    out RenderMaterialPass? saved
                )
            );
            Assert.Equal(canonical, saved!.graphicsPipeline);
        };
        RunResourceFrame(runtime, inspect);
        Assert.Contains(preview, device.destroyedPrograms);
        Assert.DoesNotContain(canonical, device.destroyedPrograms);
        Assert.Empty(projectDiagnostics.items);
    }

    [Fact]
    public void InvalidDraftProgramKeepsOnlyItsOwnLastGoodAndReportsOnlyToItsConsumer()
    {
        var material = new MaterialAsset { shader = PublicationShader("saved") };
        var provider = new PublicationProvider(m_serialization) { artifact = Publication("saved") };
        var device = new RecordingRenderDevice();
        var project = new TestDiagnosticSink();
        var preview = new TestDiagnosticSink();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, project, targetArtifacts: provider)
        );
        RenderShaderArtifact draft = Publication("draft");
        GraphicsPipelineHandle lastGood = default;
        Action<IRenderResourceService> inspect = resources =>
        {
            Assert.True(
                resources.TryResolveMaterialArtifact(
                    new RenderPersistentResourceID("preview/a"),
                    draft,
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    ShaderProgramKind.Raster,
                    null,
                    null,
                    preview,
                    out RenderMaterialPass? pass
                )
            );
            if (lastGood.isValid) Assert.Equal(lastGood, pass!.graphicsPipeline);
            lastGood = pass!.graphicsPipeline;
        };
        RunResourceFrame(runtime, inspect);
        draft = Publication("broken");
        device.failProgramName = "Publication/broken";
        RunResourceFrame(runtime, inspect);
        Assert.Empty(project.items);
        Assert.Contains(preview.items, issue => issue.code == "RENDER_PROGRAM_CREATE_FAILED");
        inspect = resources =>
        {
            Assert.True(
                resources.TryResolveGraphicsMaterial(
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    null,
                    null,
                    out RenderMaterialPass? saved
                )
            );
            Assert.Equal("saved", saved!.definition.name);
            Assert.NotEqual(lastGood, saved.graphicsPipeline);
        };
        RunResourceFrame(runtime, inspect);
        Assert.Empty(project.items);
    }

    [Fact]
    public void ShaderProgramsFollowPublishedContentNotTheLatestAssetDefinitionOrItsVersion()
    {
        RenderShaderArtifact first = Publication("first");
        RenderShaderArtifact second = Publication("second");
        ShaderAsset shader = PublicationShader("first");
        var material = new MaterialAsset { shader = shader };
        var provider = new PublicationProvider(m_serialization) { artifact = first };
        var device = new RecordingRenderDevice();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, new TestDiagnosticSink(), targetArtifacts: provider)
        );
        RenderMaterialPass Read()
        {
            RenderMaterialPass? pass = null;
            Action<IRenderResourceService> inspect = resources => Assert.True(
                resources.TryResolveGraphicsMaterial(
                    material,
                    new ShaderContractID("test.publication"),
                    new ShaderPassRoleID("draw"),
                    null,
                    null,
                    out pass
                )
            );
            RunResourceFrame(runtime, inspect);
            return Assert.IsType<RenderMaterialPass>(pass);
        }
        RenderMaterialPass original = Read();
        shader.SetDefinition(PublicationDefinition("uncompiled"), m_serialization, SerializationContext.empty);
        Assert.Equal(original.graphicsPipeline, Read().graphicsPipeline);
        provider.artifact = second;
        RenderMaterialPass replacement = Read();
        Assert.Equal("second", replacement.definition.name);
        Assert.NotEqual(original.graphicsPipeline, replacement.graphicsPipeline);
        Assert.Contains(original.graphicsPipeline, device.destroyedPrograms);
        provider.artifact = first;
        Assert.Equal("first", Read().definition.name);
        Assert.Equal(3, device.createdPrograms.Count);
    }

    [Fact]
    public void AllPreviouslyUsedPassesMustBeCreatedBeforeAnyReplacementIsPublished()
    {
        ShaderAsset shader = PublicationShader("main", "shadow");
        var material = new MaterialAsset { shader = shader };
        var provider = new PublicationProvider(m_serialization) { artifact = Publication("main", "shadow") };
        var device = new RecordingRenderDevice();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, new TestDiagnosticSink(), targetArtifacts: provider)
        );
        List<GraphicsPipelineHandle> resolved = [];
        Action<IRenderResourceService> inspect = resources =>
        {
            resolved.Clear();
            foreach (string role in new[] { "draw", "shadow" })
            {
                Assert.True(
                    resources.TryResolveGraphicsMaterial(
                        material,
                        new ShaderContractID("test.publication"),
                        new ShaderPassRoleID(role),
                        null,
                        null,
                        out RenderMaterialPass? pass
                    )
                );
                resolved.Add(pass!.graphicsPipeline);
            }
        };
        RunResourceFrame(runtime, inspect);
        GraphicsPipelineHandle[] original = resolved.ToArray();
        provider.artifact = Publication(["main", "shadow"], marker: 2);
        device.failProgramName = "Publication/shadow";
        RunResourceFrame(runtime, inspect);
        Assert.Equal(original, resolved);
        Assert.Single(device.destroyedPrograms);
        Assert.DoesNotContain(device.destroyedPrograms[0], original);
        device.failProgramName = null;
        RunResourceFrame(runtime, inspect);
        Assert.All(resolved, handle => Assert.DoesNotContain(handle, original));
        Assert.All(original, handle => Assert.Contains(handle, device.destroyedPrograms));
    }

    [Fact]
    public void CompletedRetirementFailureStillAttemptsEveryProgramExactlyOnce()
    {
        var material = new MaterialAsset { shader = PublicationShader("main", "shadow") };
        var provider = new PublicationProvider(m_serialization) { artifact = Publication("main", "shadow") };
        var device = new RecordingRenderDevice();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, new TestDiagnosticSink(), targetArtifacts: provider)
        );
        Action<IRenderResourceService> inspect = resources =>
        {
            foreach (string role in new[] { "draw", "shadow" })
            {
                Assert.True(
                    resources.TryResolveGraphicsMaterial(
                        material,
                        new ShaderContractID("test.publication"),
                        new ShaderPassRoleID(role),
                        null,
                        null,
                        out _
                    )
                );
            }
        };
        RunResourceFrame(runtime, inspect);
        device.failedProgramRetirements = 1;
        Assert.ThrowsAny<Exception>(runtime.Dispose);
        Assert.Equal(2, device.destroyedPrograms.Count);
        runtime.Dispose();
        Assert.Equal(2, device.programRetirementAttempts);
    }

    [Fact]
    public void UnfinishedRetirementKeepsProgramOwnershipUntilOwnerDrainCompletes()
    {
        var material = new MaterialAsset { shader = PublicationShader("main", "shadow") };
        var provider = new PublicationProvider(m_serialization) { artifact = Publication("main", "shadow") };
        var device = new RecordingRenderDevice();
        using var runtime = new Renderer(
            m_types,
            new Inno.Rendering.Runtime.RendererOptions(device, new TestDiagnosticSink(), targetArtifacts: provider)
        );
        Action<IRenderResourceService> inspect = resources =>
        {
            foreach (string role in new[] { "draw", "shadow" })
            {
                Assert.True(
                    resources.TryResolveGraphicsMaterial(
                        material,
                        new ShaderContractID("test.publication"),
                        new ShaderPassRoleID(role),
                        null,
                        null,
                        out _
                    )
                );
            }
        };
        RunResourceFrame(runtime, inspect);
        device.pendingProgramRetirements = 1;
        // The renderer drains its retirement queue on the owner thread. The first
        // attempt is unfinished; the same retained program must be retried before teardown completes.
        runtime.Dispose();
        Assert.Equal(2, device.destroyedPrograms.Count);
        Assert.All(device.createdPrograms, handle => Assert.Contains(handle, device.destroyedPrograms));
        Assert.Equal(3, device.programRetirementAttempts);
        runtime.Dispose();
        Assert.Equal(3, device.programRetirementAttempts);
    }

    private ShaderAsset PublicationShader(params string[] passes)
    {
        var shader = new ShaderAsset();
        m_identities.InitializePersistentIdentity(shader, Guid.NewGuid());
        shader.SetDefinition(PublicationDefinition(passes), m_serialization, SerializationContext.empty);
        return shader;
    }

    private RenderShaderArtifact Publication(params string[] passes) => Publication(passes, 1);

    private RenderShaderArtifact Publication(
        string[] passes,
        byte marker
    ) => new(
        "Publication",
        "test.noop",
        RenderShaderVariant.empty,
        new ShaderInterface([]),
        passes.Select(name => new RenderShaderPassArtifact(
            name,
            ShaderProgramKind.Raster,
            new RenderRasterState(),
            new ShaderInterface([]),
            [new RenderShaderStageArtifact(ShaderStage.Vertex, [marker]), new RenderShaderStageArtifact(ShaderStage.Fragment, [marker])]
        )).ToArray(),
        m_serialization.Serialize(PublicationDefinition(passes), SerializationContext.empty)
    );

    private static ShaderDefinition PublicationDefinition(params string[] passes)
        => new(
            "Publication",
            [],
            [],
            passes.Select(name => new ShaderPassDefinition(name, ShaderProgramKind.Raster)),
            [new ShaderTechniqueDefinition(
                new ShaderTechniqueID("default"),
                new ShaderContractID("test.publication"),
                passes.Select((
                    name,
                    index
                ) => new ShaderTechniquePass(new ShaderPassRoleID(index == 0 ? "draw" : name), name))
            )]
        );

    private sealed class PublicationProvider(SerializationRegistry serialization) : IRenderTargetArtifactProvider
    {
        internal RenderShaderArtifact? artifact;
        internal int requests;

        public ShaderDefinition ReadShaderDefinition(RenderShaderArtifact value)
            => serialization.Deserialize<ShaderDefinition>(value.definitionData.Span, SerializationContext.empty);

        public RenderTargetArtifactStatus GetShaderArtifact(
            ShaderAsset shader,
            RenderShaderVariant variant,
            GraphicsCapabilities capabilities,
            out RenderShaderArtifact? value
        ) {
            requests++;
            value = artifact;
            return value is null ? RenderTargetArtifactStatus.Pending : RenderTargetArtifactStatus.Ready;
        }

        public RenderTargetArtifactStatus GetTextureArtifact(
            RenderTextureArtifactReference texture,
            out ReadOnlyMemory<byte> value
        ) {
            value = default;
            return RenderTargetArtifactStatus.Unavailable;
        }
    }
}
