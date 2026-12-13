using System;
using System.Collections.Generic;
using Xunit;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    private readonly ColorPalette m_palette = new();

    [Fact]
    public void SceneCaptureRoutesOutsideViewportAndCommitsOneHistoryOperation()
    {
        var first = new SceneModeProbe("page");
        var second = new SceneModeProbe("orthographic");
        using var page = new EditorSceneViewportSession("page-1", m_runtime.interactions);
        using var ortho = new EditorSceneViewportSession("ortho-1", m_runtime.interactions);
        page.SetMode(first);
        ortho.SetMode(second);
        Assert.Equal("page", page.DescribeView(default)?.outputKind);
        Assert.Equal("orthographic", ortho.DescribeView(default)?.outputKind);

        page.SetTool(new SceneBrushProbe());
        var down = new EditorSceneInput(EditorSceneInputPhase.Down, pointerID: 7, changedButton: MouseButton.Left);
        Assert.True(page.HandleInput(down).capture);
        Assert.Equal(7, page.capturedPointerID);
        Assert.False(page.HandleInput(down with { pointerID = 8, phase = EditorSceneInputPhase.Move }).handled);
        Assert.False(ortho.HandleInput(down with { phase = EditorSceneInputPhase.Hover }).handled);
        Assert.Equal(EditorSceneInputPhase.Hover, Assert.Single(second.inputs));
        Assert.Empty(first.inputs);

        Assert.True(page.HandleInput(down with { phase = EditorSceneInputPhase.Move, position = new Vector2(-3f, -8f) }).handled);
        Assert.True(page.HandleInput(down with { phase = EditorSceneInputPhase.Up }).release);
        Assert.Null(page.capturedPointerID);
        Assert.Equal(2, NeutralHistoryHandler.value);
        IEditorHistory history = m_runtime.interactions.history;
        Assert.Equal("Paint", history.undoName);
        Assert.True(history.Undo().succeeded);
        Assert.Equal(0, NeutralHistoryHandler.value);
        Assert.False(history.canUndo);
    }

    [Fact]
    public void SceneOverlayDrawsActiveToolAfterTheModeInItsOwnViewport()
    {
        var sample = new EditorSceneViewSample(new Vector2(640f, 480f), 1280, 960, 0f);
        var pick = new Vector2(12f, 16f);
        var modeLine = new EditorSceneOverlayLine(default(Vector2), new Vector2(20f, 0f), m_palette.white);
        var toolLine = new EditorSceneOverlayLine(default(Vector2), new Vector2(0f, 20f), m_palette.white);
        var command = new EditorSceneCommand("Frame", new EditorActionRequest("tests/frame"));
        var modePlan = new EditorSceneViewPlan
        {
            outputKind = "page",
            overlay = [modeLine],
            contributorPick = pick,
            showContributorGizmos = true,
            commands = [command]
        };
        var mode = new SceneModeProbe("page") { plan = modePlan };
        using var viewport = new EditorSceneViewportSession("page", m_runtime.interactions);
        using var other = new EditorSceneViewportSession("other", m_runtime.interactions);
        viewport.SetMode(mode);
        other.SetMode(new SceneModeProbe("other") { plan = modePlan });
        viewport.SetTool(new SceneOverlayProbe(DrawToolOverlay));

        EditorSceneViewPlan result = Assert.IsType<EditorSceneViewPlan>(viewport.DescribeView(sample));
        Assert.Equal(new[] { modeLine, toolLine }, result.overlay);
        Assert.Equal("page", result.outputKind);
        Assert.Equal(pick, result.contributorPick);
        Assert.True(result.showContributorGizmos);
        Assert.Equal(command, Assert.Single(result.commands));
        Assert.Same(modePlan, other.DescribeView(sample));
        Assert.Equal(modeLine, Assert.Single(modePlan.overlay));

        viewport.SetTool(null);
        Assert.Same(modePlan, viewport.DescribeView(sample));

        IReadOnlyList<EditorSceneOverlayLine> DrawToolOverlay(EditorSceneViewSample frame)
        {
            Assert.Equal(sample, frame);
            Assert.Equal(sample, mode.lastSample);
            return [toolLine];
        }
    }

    [Theory]
    [InlineData(EditorSceneCancelReason.Escape)]
    [InlineData(EditorSceneCancelReason.CaptureLost)]
    [InlineData(EditorSceneCancelReason.FocusLost)]
    [InlineData(EditorSceneCancelReason.ToolChanged)]
    [InlineData(EditorSceneCancelReason.PreviewRetired)]
    [InlineData(EditorSceneCancelReason.ExtensionsReloaded)]
    public void SceneCancellationRollsBackAndNotifiesTheModeOnce(EditorSceneCancelReason reason)
    {
        var mode = new SceneModeProbe("ortho");
        using var viewport = new EditorSceneViewportSession("test", m_runtime.interactions);
        viewport.SetMode(mode);
        viewport.SetTool(new SceneBrushProbe());
        mode.events.Clear();
        Assert.True(viewport.HandleInput(new EditorSceneInput(EditorSceneInputPhase.Down, pointerID: 3)).capture);
        Assert.Equal(1, NeutralHistoryHandler.value);

        switch (reason)
        {
            case EditorSceneCancelReason.Escape:
                Assert.True(viewport.HandleInput(new EditorSceneInput(EditorSceneInputPhase.KeyDown, key: KeyCode.Escape)).release);
                break;
            case EditorSceneCancelReason.CaptureLost:
                Assert.True(viewport.HandleInput(new EditorSceneInput(EditorSceneInputPhase.Cancel, pointerID: 3)).release);
                break;
            case EditorSceneCancelReason.ToolChanged:
                viewport.SetTool(null);
                break;
            case EditorSceneCancelReason.ExtensionsReloaded:
                viewport.SetMode(null, reason);
                break;
            default:
                viewport.Cancel(reason);
                break;
        }
        if (reason != EditorSceneCancelReason.ToolChanged)
        {
            viewport.Cancel(reason);
        }

        Assert.Null(viewport.capturedPointerID);
        Assert.Equal(0, NeutralHistoryHandler.value);
        Assert.False(m_runtime.interactions.history.canUndo);
        if (reason == EditorSceneCancelReason.ExtensionsReloaded)
        {
            Assert.Equal(new[] { reason.ToString(), "disposed" }, mode.events);
        }
        else
        {
            Assert.Equal(reason.ToString(), Assert.Single(mode.events));
        }
    }

    [Fact]
    public void SceneModeResolutionUsesManualAffinityProjectDefaultThenRegistrationOrder()
    {
        Guid platformer = Guid.NewGuid();
        Guid novel = Guid.NewGuid();
        Guid empty = Guid.NewGuid();
        Guid mixed = Guid.NewGuid();
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        context.SetLayoutSection("SceneModes", new Dictionary<string, string> { ["defaultMode"] = "tests.scene.page" });
        _ = context.SaveLayoutIfChanged();
        using EditorInteractionRuntime runtime = CreateRuntime(context);
        runtime.Start();
        IEditorInteractionHost host = runtime.interactions;
        using var viewport = new EditorSceneViewportSession("resolution", host);
        using var other = new EditorSceneViewportSession("other", host);
        Assert.Equal("tests.scene.platformer", host.UpdateSceneMode(viewport, platformer, IsPlatformer));
        Assert.Equal("tests.scene.page", host.UpdateSceneMode(viewport, novel, IsNovel));
        Assert.Equal("tests.scene.page", host.UpdateSceneMode(viewport, mixed, type => IsNovel(type) || IsPlatformer(type)));
        Assert.Equal("tests.scene.page", host.UpdateSceneMode(viewport, empty, static _ => false));

        Assert.Equal("tests.scene.platformer", host.UpdateSceneMode(viewport, platformer, IsPlatformer));
        Assert.True(host.SelectSceneMode(viewport, "tests.scene.page"));
        Assert.Equal("tests.scene.platformer", host.UpdateSceneMode(other, platformer, IsPlatformer));
        Assert.Equal("tests.scene.page", host.UpdateSceneMode(viewport, novel, IsNovel));
        Assert.Equal("tests.scene.page", host.UpdateSceneMode(viewport, platformer, IsPlatformer));

        _ = context.SaveLayoutIfChanged();
        var reloaded = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        Assert.True(reloaded.TryGetLayoutSection("SceneModes", out IReadOnlyDictionary<string, string> saved));
        var settings = new Dictionary<string, string>(saved) { ["defaultMode"] = "removed.mode" };
        reloaded.SetLayoutSection("SceneModes", settings);
        using EditorInteractionRuntime restarted = CreateRuntime(reloaded);
        restarted.Start();
        IEditorInteractionHost newHost = restarted.interactions;
        using var reopened = new EditorSceneViewportSession("resolution", newHost);
        Assert.Equal("tests.scene.page", newHost.UpdateSceneMode(reopened, platformer, IsPlatformer));
        Assert.Equal("tests.scene.platformer", newHost.UpdateSceneMode(reopened, empty, static _ => false));

        m_types.Rebuild();
        _ = restarted.panelCount;
        Assert.False(reopened.hasMode);
        Assert.Equal("tests.scene.page", newHost.UpdateSceneMode(reopened, platformer, IsPlatformer));
    }

    [Fact]
    public void DiscoveredSceneSessionsRetireWithTheActualExtensionGeneration()
    {
        IEditorInteractionHost host = m_runtime.interactions;
        using var viewport = new EditorSceneViewportSession("registered", host);
        Assert.Contains(host.GetSceneModes(), mode => mode.id == "tests.scene.page");
        Assert.Equal("tests.scene.brush", Assert.Single(host.GetSceneTools("tests.scene.page")).id);
        Assert.True(host.OpenSceneMode(viewport, "tests.scene.page"));
        Assert.True(host.OpenSceneTool(viewport, "tests.scene.brush"));
        Assert.False(host.OpenSceneTool(viewport, "tests.scene.incompatible"));
        Assert.True(viewport.HandleInput(new EditorSceneInput(EditorSceneInputPhase.Down, pointerID: 1)).capture);
        Assert.Equal(1, NeutralHistoryHandler.value);

        m_types.Rebuild();
        _ = m_runtime.panelCount;

        Assert.False(viewport.hasMode);
        Assert.Null(viewport.capturedPointerID);
        Assert.Equal(0, NeutralHistoryHandler.value);
        Assert.False(host.history.canUndo);
        Assert.Null(viewport.DescribeView(default));
        Assert.True(host.OpenSceneMode(viewport, "tests.scene.page"));
        Assert.Equal("page", viewport.DescribeView(default)?.outputKind);
    }

    private static bool IsPlatformer(Type type) => type == typeof(SideScrollCamera);

    private static bool IsNovel(Type type) => type == typeof(NovelStage);

    private sealed class SideScrollCamera;

    private sealed class NovelStage;

    [EditorSceneMode("tests.scene.platformer", "Platformer", order = -1)]
    private sealed class RegisteredSideScrollMode : IEditorSceneMode, IEditorSceneModeAffinity
    {
        public int Rate(EditorSceneModeAffinityContext context) => context.Contains<SideScrollCamera>() ? 10 : 0;

        public IEditorSceneModeSession Open(EditorSceneModeContext context) => new SceneModeProbe("platformer");
    }

    [EditorSceneMode("tests.scene.page", "Page")]
    private sealed class RegisteredSceneMode : IEditorSceneMode, IEditorSceneModeAffinity
    {
        public int Rate(EditorSceneModeAffinityContext context) => context.Contains<NovelStage>() ? 20 : 0;

        public IEditorSceneModeSession Open(EditorSceneModeContext context) => new SceneModeProbe("page");
    }

    private sealed class SceneModeProbe(string output) : IEditorSceneMode, IEditorSceneModeSession
    {
        public IEditorSceneModeSession Open(EditorSceneModeContext context) => this;

        public EditorSceneViewPlan DescribeView(EditorSceneViewSample sample)
        {
            lastSample = sample;
            return plan ?? new EditorSceneViewPlan { outputKind = output };
        }

        public EditorSceneInputResult HandleInput(EditorSceneInput input)
        {
            inputs.Add(input.phase);
            return default;
        }

        public void Cancel(EditorSceneCancelReason reason) => events.Add(reason.ToString());

        public void Dispose() => events.Add("disposed");

        internal List<EditorSceneInputPhase> inputs { get; } = [];
        internal List<string> events { get; } = [];
        internal EditorSceneViewPlan? plan { get; init; }
        internal EditorSceneViewSample lastSample { get; private set; }
    }

    [EditorSceneTool("tests.scene.brush", "Brush", "tests.scene.page")]
    private sealed class SceneBrushProbe : IEditorSceneTool
    {
        public IEditorSceneToolSession Open(EditorSceneToolContext context) => new BrushSession(context.viewport.edits);

        private sealed class BrushSession(EditorSceneGesture edits) : IEditorSceneToolSession
        {
            public EditorSceneInputResult HandleInput(EditorSceneInput input)
            {
                if (input.phase == EditorSceneInputPhase.Down)
                {
                    edits.Begin("Paint");
                }
                if (input.phase is EditorSceneInputPhase.Down or EditorSceneInputPhase.Move)
                {
                    Assert.True(edits.Execute(new EditorActionRequest("tests/owned-history")).succeeded);
                }
                return new EditorSceneInputResult(true, capture: input.phase == EditorSceneInputPhase.Down);
            }

            public void Cancel(EditorSceneCancelReason reason) {}

            public void Dispose() {}
        }
    }

    private sealed class SceneOverlayProbe(Func<EditorSceneViewSample, IReadOnlyList<EditorSceneOverlayLine>> draw)
        : IEditorSceneTool, IEditorSceneToolSession
    {
        public IEditorSceneToolSession Open(EditorSceneToolContext context) => this;

        public IReadOnlyList<EditorSceneOverlayLine> DescribeOverlay(EditorSceneViewSample sample) => draw(sample);

        public EditorSceneInputResult HandleInput(EditorSceneInput input) => default;

        public void Cancel(EditorSceneCancelReason reason) {}

        public void Dispose() {}
    }
}
