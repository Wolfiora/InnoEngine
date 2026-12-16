using System;
using System.Linq;
using Xunit;
using Inno.Rendering;

namespace Inno.Rendering.Tests;

public sealed class RenderGraphMutationTests
{
    [Fact]
    public void GraphsWithTheSameGenerationRejectEachOthersHandles()
    {
        RenderGraphBuilder first = CreateGraph();
        RenderGraphBuilder second = CreateGraph();
        RenderTextureHandle firstTexture = first.CreateTexture("First", Descriptor());
        RenderTextureHandle secondTexture = second.CreateTexture("Second", Descriptor());

        Assert.Throws<ArgumentException>(() => second.MarkOutput(firstTexture));
        Assert.Throws<ArgumentException>(() => first.MarkOutput(secondTexture));
        second.MarkOutput(secondTexture);
    }

    [Fact]
    public void LaterScopeCannotChangeAnyPreviouslyAcceptedPassDeclaration()
    {
        RenderGraphBuilder graph = CreateGraph();
        RasterPassBuilder accepted = graph.AddRasterPass("Accepted", new RenderPhaseID("first"), 0, Execute);
        accepted.HasSideEffect();
        using (RenderGraphMutationScope mutation = graph.BeginMutationScope())
        {
            Assert.Throws<InvalidOperationException>(() => accepted.Before(new RenderPhaseID("late")));
            Assert.Throws<InvalidOperationException>(() => accepted.After(new RenderPhaseID("late")));
            Assert.Throws<InvalidOperationException>(() => accepted.AllowParallelRecording());
            Assert.Throws<InvalidOperationException>(() => accepted.ClearPresentationTarget(default));
            mutation.Commit();
        }
        Assert.Equal("Accepted", Assert.Single(graph.Compile().graph!.passes).name);
    }

    [Fact]
    public void InvalidCommitRollsBackOutputsResourcesPhasesAndValidation()
    {
        RenderGraphBuilder graph = CreateGraph();
        graph.AddRasterPass("Accepted", new RenderPhaseID("first"), 0, Execute).HasSideEffect();
        RenderGraphValidationResult baseline = graph.Validate();
        using (RenderGraphMutationScope mutation = graph.BeginMutationScope())
        {
            RenderTextureHandle texture = graph.CreateTexture("Missing Producer", Descriptor());
            graph.AddRasterPass("Invalid", new RenderPhaseID("bad"), 0, Execute).ReadTexture(texture).HasSideEffect();
            graph.MarkOutput(texture);
            Assert.False(graph.Validate().isValid);
            Assert.Throws<InvalidOperationException>(() => mutation.Commit());
        }
        RenderGraphValidationResult restored = graph.Validate();
        Assert.Same(baseline, restored);
        Assert.True(restored.isValid);
        Assert.Equal(baseline.passCount, restored.passCount);
        Assert.Equal(baseline.textureCount, restored.textureCount);
        Assert.Empty(restored.diagnostics);
        Assert.Equal("Accepted", Assert.Single(graph.Compile().graph!.passes).name);
    }

    [Fact]
    public void RolledBackHandlesAndPassBuildersCannotAliasNewDeclarations()
    {
        RenderGraphBuilder graph = CreateGraph();
        RenderTextureHandle retired;
        RenderBufferHandle retiredBuffer;
        RasterPassBuilder retiredPass;
        using (graph.BeginMutationScope())
        {
            retired = graph.CreateTexture("Retired", Descriptor());
            retiredBuffer = graph.CreateBuffer("Retired Buffer", new RenderBufferDescriptor(16, 4, RenderBufferUsage.Vertex));
            retiredPass = graph.AddRasterPass("Retired", new RenderPhaseID("retired"), 0, Execute);
        }
        RenderTextureHandle current = graph.CreateTexture("Current", Descriptor());
        RenderBufferHandle currentBuffer = graph.CreateBuffer(
            "Current Buffer",
            new RenderBufferDescriptor(16, 4, RenderBufferUsage.Vertex)
        );
        Assert.NotEqual(retired, current);
        Assert.NotEqual(retiredBuffer, currentBuffer);
        Assert.Throws<ArgumentException>(() => graph.MarkOutput(retired));
        Assert.Throws<ArgumentException>(() => graph.MarkOutput(retiredBuffer));
        Assert.Throws<InvalidOperationException>(() => retiredPass.HasSideEffect());
        graph.AddRasterPass("Current", new RenderPhaseID("current"), 0, Execute).UseColorAttachment(current, 0, RenderLoadAction.Clear);
        graph.MarkOutput(current);
        Assert.True(graph.Compile().succeeded);
    }

    [Fact]
    public void NestedCommitRemainsOwnedByOuterRollbackAndScopesEnforceNesting()
    {
        RenderGraphBuilder graph = CreateGraph();
        RenderGraphMutationScope outer = graph.BeginMutationScope();
        RenderGraphMutationScope inner = graph.BeginMutationScope();
        graph.AddRasterPass("Nested", new RenderPhaseID("nested"), 0, Execute).HasSideEffect();
        Assert.Throws<InvalidOperationException>(() => outer.Dispose());
        Assert.Throws<InvalidOperationException>(() => graph.Compile());
        inner.Commit();
        Assert.Throws<InvalidOperationException>(() => graph.CreateTexture("Too Late", Descriptor()));
        inner.Dispose();
        outer.Dispose();
        Assert.Empty(graph.Compile().graph!.passes);
    }

    [Fact]
    public void RollbackRemovesNameScopeWithoutLateDisposalRemovingAnotherScope()
    {
        RenderGraphBuilder graph = CreateGraph();
        RenderGraphNameScope retired;
        using (graph.BeginMutationScope())
        {
            retired = graph.BeginNameScope("Retired");
        }
        using (graph.BeginNameScope("Current"))
        {
            retired.Dispose();
            graph.AddRasterPass("Visible", new RenderPhaseID("visible"), 0, Execute).HasSideEffect();
        }
        Assert.Equal("Current/Visible", Assert.Single(graph.Compile().graph!.passes).name);
    }

    [Fact]
    public void MutationCannotCloseAnEarlierNameScopeOrChangeItsPrefix()
    {
        RenderGraphBuilder graph = CreateGraph();
        using RenderGraphNameScope name = graph.BeginNameScope("Accepted");
        using (graph.BeginMutationScope())
        {
            Assert.Throws<InvalidOperationException>(() => name.Dispose());
        }
        graph.AddRasterPass("Visible", new RenderPhaseID("visible"), 0, Execute).HasSideEffect();
        Assert.Equal("Accepted/Visible", Assert.Single(graph.Compile().graph!.passes).name);
    }

    [Fact]
    public void AcceptedFuturePhaseOrderingStillDetectsALaterCycleAndRollsBack()
    {
        RenderGraphBuilder graph = CreateGraph();
        graph.AddRasterPass("First", new RenderPhaseID("first"), 0, Execute).HasSideEffect().Before(new RenderPhaseID("future"));
        using (RenderGraphMutationScope accepted = graph.BeginMutationScope())
        {
            accepted.Commit();
        }
        using (graph.BeginMutationScope())
        {
            graph.AddRasterPass("Future", new RenderPhaseID("future"), 0, Execute).HasSideEffect().Before(new RenderPhaseID("first"));
            Assert.Contains(graph.Validate().diagnostics, diagnostic => diagnostic.code == "RENDER_GRAPH_CYCLE");
        }
        using (RenderGraphMutationScope next = graph.BeginMutationScope())
        {
            graph.AddRasterPass("Valid", new RenderPhaseID("future"), 0, Execute).HasSideEffect();
            next.Commit();
        }
        Assert.Equal(new[] { "First", "Valid" }, graph.Compile().graph!.passes.Select(static pass => pass.name));
    }

    [Fact]
    public void IncrementalSharedResourceAnalysisMatchesTheCompleteGraph()
    {
        string[] Build(bool incremental)
        {
            RenderGraphBuilder graph = CreateGraph();
            RenderTextureHandle texture = graph.CreateTexture("Shared", Descriptor());
            for (int index = 0; index < 12; index++)
            {
                using RenderGraphMutationScope? mutation = incremental ? graph.BeginMutationScope() : null;
                graph.AddRasterPass("Writer" + index, new RenderPhaseID("write"), 0, Execute)
                    .UseColorAttachment(texture, 0, index == 0 ? RenderLoadAction.Clear : RenderLoadAction.Load);
                graph.AddRasterPass("Reader" + index, new RenderPhaseID("read"), 0, Execute).ReadTexture(texture).HasSideEffect();
                mutation?.Commit();
            }
            graph.MarkOutput(texture);
            return graph.Compile().graph!.passes.Select(static pass => pass.name).ToArray();
        }
        Assert.Equal(Build(false), Build(true));
    }

    [Fact]
    public void EditingAnUncommittedValidatedPassRebuildsItsAnalysis()
    {
        RenderGraphBuilder graph = CreateGraph();
        RasterPassBuilder first = graph.AddRasterPass("First", new RenderPhaseID("first"), 0, Execute);
        first.HasSideEffect();
        graph.AddRasterPass("Last", new RenderPhaseID("last"), 0, Execute).HasSideEffect();
        Assert.True(graph.Validate().isValid);
        first.After(new RenderPhaseID("last"));
        Assert.Equal(new[] { "Last", "First" }, graph.Compile().graph!.passes.Select(static pass => pass.name));
    }

    private static RenderGraphBuilder CreateGraph()
        => new(
            1,
            new GraphicsCapabilities(
                GraphicsApi.noop,
                GraphicsCapability.None,
                new GraphicsLimits(64, 8, 16_384, 16),
                Enum.GetValues<RenderTextureFormat>(),
                Enum.GetValues<RenderTextureFormat>(),
                [],
                [],
                false,
                false
            )
        );

    private static RenderTextureDescriptor Descriptor()
        => new(32, 32, RenderTextureFormat.RGBA8, RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled);

    private static void Execute(
        int payload,
        RenderPassContext context
    ) {}
}
