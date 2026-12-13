using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime.Tests;

[Collection(nameof(RenderRuntimeFixture))]
public sealed class RenderOverlayAdmissionTests : RenderRuntimeFixture
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverlayIsComposedAfterWorldColorAndBeforePresentation(bool presentationEncodesSrgb)
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        proxy.primaryPresentationEncodesSrgb = presentationEncodesSrgb;
        var source = new NeutralOverlaySource(runtime.resources);
        runtime.RegisterOverlaySource(source);

        RenderFrame(runtime);

        AssertNoOverlayIssues(diagnostics);
        RenderOverlayContext context = Assert.Single(source.contexts);
        Assert.Equal("primary", context.outputID);
        Assert.Equal((800, 600), (context.width, context.height));
        List<string> passes = PassNames(proxy);
        int world = passes.FindIndex(name => name.Contains("Layer 1", StringComparison.Ordinal));
        int overlay = passes.FindIndex(name => name.Contains("Overlay 1", StringComparison.Ordinal));
        Assert.True(world >= 0 && overlay > world, string.Join("\n", passes));
        if (presentationEncodesSrgb)
        {
            Assert.Equal(passes.Count - 1, overlay);
        }
        else
        {
            Assert.Contains("Output Transfer", passes[^1], StringComparison.Ordinal);
            Assert.Equal(passes.Count - 2, overlay);
        }
        CompiledRenderTexture imported = Assert.Single(
            proxy.lastGraph!.textures,
            texture => texture.imported && texture.name.Contains("Overlay 1", StringComparison.Ordinal)
        );
        Assert.Contains(imported.persistentHandle, proxy.createdTextures);
        runtime.Detach();
    }

    [Fact]
    public void OutputWithoutSubmissionsKeepsTheDirectWorldPath()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources) { submit = false };
        runtime.RegisterOverlaySource(source);

        RenderFrame(runtime);

        AssertNoOverlayIssues(diagnostics);
        Assert.Single(source.contexts);
        Assert.DoesNotContain(PassNames(proxy), name => name.Contains("Overlay", StringComparison.Ordinal));
        Assert.DoesNotContain(PassNames(proxy), name => name.Contains("Layer 1", StringComparison.Ordinal));
        runtime.Detach();
    }

    [Fact]
    public void StaleVersionAndRevisionMismatchAreRejectedWithoutDroppingWorldColor()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources) { version = 2, textureRevision = 2 };
        runtime.RegisterOverlaySource(source);
        RenderFrame(runtime);
        AssertNoOverlayIssues(diagnostics);
        Assert.Contains(PassNames(proxy), name => name.Contains("Overlay 1", StringComparison.Ordinal));

        source.version = 1;
        source.textureRevision = 1;
        RenderFrame(runtime);
        AssertRejected(diagnostics, "stale version 1 after version 2");
        AssertWorldOnly(proxy);

        source.version = 3;
        source.textureRevision = 2;
        RenderFrame(runtime);
        AssertRejected(diagnostics, "not live at revision 3");
        AssertWorldOnly(proxy);

        source.version = 3;
        source.textureRevision = 3;
        RenderFrame(runtime);
        AssertNoOverlayIssues(diagnostics);
        Assert.Contains(PassNames(proxy), name => name.Contains("Overlay 1", StringComparison.Ordinal));
        runtime.Detach();
    }

    [Fact]
    public void ForeignOutputAndOutOfBoundsGeometryAreRejected()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources) { outputID = "scene" };
        runtime.RegisterOverlaySource(source);
        RenderFrame(runtime);
        AssertRejected(diagnostics, "submission for output 'scene'");
        AssertWorldOnly(proxy);

        source.outputID = "primary";
        source.destination = new RenderViewport(750, 0, 100, 50);
        RenderFrame(runtime);
        AssertRejected(diagnostics, "outside the 800x600 output");
        AssertWorldOnly(proxy);
        runtime.Detach();
    }

    [Fact]
    public void ReleasedTextureIsRejectedAndRetiredAfterTheBorrowingGraph()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources);
        runtime.RegisterOverlaySource(source);
        RenderFrame(runtime);
        PersistentTextureHandle borrowed = Assert.Single(
            proxy.lastGraph!.textures,
            texture => texture.imported && texture.name.Contains("Overlay 1", StringComparison.Ordinal)
        ).persistentHandle;
        Assert.DoesNotContain(borrowed, proxy.destroyedTextures);

        runtime.resources.Release(NeutralOverlaySource.TEXTURE);
        Assert.DoesNotContain(borrowed, proxy.destroyedTextures);
        source.acquire = false;
        RenderFrame(runtime);

        AssertRejected(diagnostics, "not live at revision 1");
        AssertWorldOnly(proxy);
        Assert.Contains(borrowed, proxy.destroyedTextures);
        runtime.Detach();
    }

    [Fact]
    public void FailingSourceIsIsolatedAndRegistrationChangesApplyAtTheNextFrame()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources) { fail = true };
        runtime.RegisterOverlaySource(source);
        Assert.Throws<ArgumentException>(() => runtime.RegisterOverlaySource(source));

        RenderFrame(runtime);
        Assert.Contains(diagnostics.items, item => item.code == "RENDER_OVERLAY_SOURCE_FAILED");
        AssertWorldOnly(proxy);

        source.fail = false;
        RenderFrame(runtime);
        AssertNoOverlayIssues(diagnostics);
        Assert.Contains(PassNames(proxy), name => name.Contains("Overlay 1", StringComparison.Ordinal));

        Assert.True(runtime.UnregisterOverlaySource(source));
        Assert.False(runtime.UnregisterOverlaySource(source));
        int calls = source.contexts.Count;
        RenderFrame(runtime);
        Assert.Equal(calls, source.contexts.Count);
        AssertWorldOnly(proxy);
        runtime.Detach();
    }

    [Fact]
    public void ExplicitViewOutputComposesIntoItsOwnTexture()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        FirstTestRenderModel.enabled = false;
        var view = new RenderTexture(
            "Scene view",
            new RenderTextureDescriptor(
                64,
                32,
                RenderTextureFormat.RGBA8Srgb,
                RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled
            )
        );
        var source = new NeutralOverlaySource(runtime.resources)
        {
            outputID = "scene",
            destination = new RenderViewport(4, 2, 32, 16),
            opacity = 0.25f
        };
        runtime.RegisterOverlaySource(source);
        var request = new RenderRequest(
            "Scene View",
            RenderTarget.FromTexture(view),
            new RenderViewport(0, 0, 64, 32),
            new RenderPipelineAsset { pipelineTypeId = CompositionLayerPipeline.EXTENSION_ID }
        );
        Assert.Throws<ArgumentException>(() => runtime.Submit(request, replaceQueued: false, " "));
        Assert.Throws<ArgumentException>(() => runtime.SubmitComposition(
            "Scene View",
            request.target,
            request.viewport,
            RenderTextureFormat.RGBA8Srgb,
            [request],
            outputID: " "
        ));

        BeginRenderFrame(runtime, 0f);
        runtime.Submit(request, replaceQueued: false, "scene");
        runtime.Render(default);
        runtime.AfterRender(default);
        runtime.EndFrame(default);

        AssertNoOverlayIssues(diagnostics);
        RenderOverlayContext context = Assert.Single(source.contexts, item => item.outputID == "scene");
        Assert.Equal((64, 32), (context.width, context.height));
        List<string> passes = PassNames(proxy);
        int world = passes.FindIndex(name => name.Contains("Scene View/Layer 1", StringComparison.Ordinal));
        int overlay = passes.FindIndex(name => name.Contains("Scene View/Overlay 1", StringComparison.Ordinal));
        Assert.True(world >= 0 && overlay > world, string.Join("\n", passes));
        Assert.True(runtime.targets.TryGetTexture(view, out PersistentTextureHandle output));
        Assert.Contains(proxy.lastGraph!.textures, texture => texture.imported && texture.persistentHandle == output);
        runtime.Detach();
    }

    [Fact]
    public void LayerOverlayRecordsProducerPassesBetweenWorldColorAndComposition()
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources) { recordLayer = RecordHudLayer };
        runtime.RegisterOverlaySource(source);

        RenderFrame(runtime);

        AssertNoOverlayIssues(diagnostics);
        List<string> passes = PassNames(proxy);
        int world = passes.FindIndex(name => name.Contains("Layer 1", StringComparison.Ordinal));
        int hud = passes.FindIndex(name => name.Contains("HUD Mesh", StringComparison.Ordinal));
        int overlay = passes.FindIndex(
            name => name.Contains("Overlay 1", StringComparison.Ordinal) && !name.Contains("HUD", StringComparison.Ordinal)
        );
        Assert.True(world >= 0 && hud > world && overlay > hud, string.Join("\n", passes));
        CompiledRenderTexture layer = Assert.Single(
            proxy.lastGraph!.textures,
            texture => !texture.imported && texture.name.Contains("Overlay 1 Layer", StringComparison.Ordinal)
        );
        Assert.Equal((100, 50), (layer.descriptor.width, layer.descriptor.height));
        Assert.DoesNotContain(
            proxy.lastGraph.textures,
            texture => texture.imported && texture.name.Contains("Overlay", StringComparison.Ordinal)
        );
        runtime.Detach();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedLayerRecordingRollsBackOnlyItsOverlay(bool throws)
    {
        using RenderRuntime runtime = CreateRuntime(out TestDeviceProxy proxy, out TestDiagnosticSink diagnostics);
        var source = new NeutralOverlaySource(runtime.resources)
        {
            recordLayer = throws ? ThrowAfterHudPass : static _ => {}
        };
        runtime.RegisterOverlaySource(source);

        RenderFrame(runtime);

        AssertRejected(diagnostics, throws ? "a layer that failed to record" : "RENDER_GRAPH_UNINITIALIZED_READ");
        Assert.DoesNotContain(diagnostics.items, item => item.code == "RENDER_OUTPUT_COMPOSITION_FAILED");
        AssertWorldOnly(proxy);
        Assert.DoesNotContain(PassNames(proxy), name => name.Contains("HUD Mesh", StringComparison.Ordinal));
        runtime.Detach();
    }

    private RenderRuntime CreateRuntime(
        out TestDeviceProxy proxy,
        out TestDiagnosticSink diagnostics
    ) {
        IRenderDevice device = TestDeviceProxy.Create(out proxy);
        proxy.presentationSize = new RenderPresentationSize(800, 600);
        FirstTestRenderModel.enabled = true;
        diagnostics = new TestDiagnosticSink();
        return new RenderRuntime(
            m_types,
            device,
            diagnostics,
            compositionProgramProvider: new TestCompositionProgramProvider()
        );
    }

    private static void RenderFrame(RenderRuntime runtime)
    {
        BeginRenderFrame(runtime, 0f);
        runtime.Render(default);
        runtime.AfterRender(default);
        runtime.EndFrame(default);
    }

    private static List<string> PassNames(TestDeviceProxy proxy)
    {
        Assert.NotNull(proxy.lastGraph);
        return proxy.lastGraph.passes.Select(pass => pass.name).ToList();
    }

    private static void AssertWorldOnly(TestDeviceProxy proxy)
    {
        List<string> passes = PassNames(proxy);
        Assert.NotEmpty(passes);
        Assert.DoesNotContain(passes, name => name.Contains("Overlay", StringComparison.Ordinal));
    }

    private static void RecordHudLayer(RenderOverlayLayerContext context)
        => context.graph.AddRasterPass("HUD Mesh", new RenderPhaseID("tests.overlay.hud"), 0, static (
            _,
            _
        ) => {}).UseColorAttachment(
            context.layer,
            0,
            RenderLoadAction.Clear,
            RenderStoreAction.Store,
            new RenderClearColor(0f, 0f, 0f, 0f)
        );

    private static void ThrowAfterHudPass(RenderOverlayLayerContext context)
    {
        RecordHudLayer(context);
        throw new InvalidOperationException("The HUD layer producer failed after recording a pass.");
    }

    private static void AssertNoOverlayIssues(TestDiagnosticSink diagnostics)
        => Assert.DoesNotContain(
            diagnostics.items,
            item => (
                item.code.StartsWith("RENDER_OVERLAY_", StringComparison.Ordinal)
                || item.code == "RENDER_OUTPUT_COMPOSITION_FAILED"
            )
        );

    private static void AssertRejected(
        TestDiagnosticSink diagnostics,
        string reason
    ) => Assert.Contains(
        diagnostics.items,
        item => item.code == "RENDER_OVERLAY_REJECTED" && item.message.Contains(reason, StringComparison.Ordinal)
    );

    private sealed class NeutralOverlaySource(IRenderResourceService resources) : IRenderOverlaySource
    {
        internal static readonly RenderPersistentResourceID TEXTURE = new("tests.overlay.neutral");

        public void CollectOverlays(
            RenderOverlayContext context,
            ICollection<RenderOverlay> overlays
        ) {
            contexts.Add(context);
            if (!submit)
            {
                return;
            }
            if (recordLayer is not null)
            {
                overlays.Add(new RenderOverlay(outputID, version, destination, recordLayer, opacity));
                return;
            }
            if (acquire)
            {
                _ = resources.AcquireTexture(
                    TEXTURE,
                    textureRevision,
                    new RenderTextureDescriptor(100, 50, RenderTextureFormat.RGBA8Srgb, RenderTextureUsage.Sampled),
                    [new RenderTextureSubresourceData(0, 0, new byte[100 * 50 * 4])],
                    "Neutral overlay"
                );
            }
            overlays.Add(new RenderOverlay(outputID, TEXTURE, version, destination, opacity));
            if (fail)
            {
                throw new InvalidOperationException("The neutral overlay producer failed after a partial submission.");
            }
        }

        internal List<RenderOverlayContext> contexts { get; } = [];
        internal string outputID { get; set; } = "primary";
        internal long textureRevision { get; set; } = 1;
        internal long version { get; set; } = 1;
        internal RenderViewport destination { get; set; } = new(10, 20, 100, 50);
        internal float opacity { get; set; } = 0.5f;
        internal bool acquire { get; set; } = true;
        internal bool submit { get; set; } = true;
        internal bool fail { get; set; }
        internal Action<RenderOverlayLayerContext>? recordLayer { get; set; }
    }
}
