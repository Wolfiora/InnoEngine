using System;
using System.Collections.Generic;
using Xunit;
using Inno.Assets;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Testing.Runtime;
using Inno.UI.Runtime;

namespace Inno.UI.Tests;

public sealed class UICompositionAdapterTests
{
    [Fact]
    public void AdapterPublishesVersionedMultiViewSubmissionsAndDeterministicallyRetiresOwnedResources()
    {
        var backend = new FrameProducingBackend();
        using UIModule runtime = ModuleFixture.Start<UIModule>(
            backend,
            new Inno.Runtime.Contracts.RuntimeContent(new EmptyArtifacts(), () => Inno.References.ContentReadScope.empty)
        );

        var admission = new NeutralCompositionAdmission();
        var primarySurface = new UIRenderSurface(runtime, new UIContextOptions("hud-primary", 640, 360, 1f));
        var secondarySurface = new UIRenderSurface(runtime, new UIContextOptions("hud-secondary", 320, 180, 2f));

        using var primary = new UICompositionAdapter("view/game-main", primarySurface, admission);
        using var secondary = new UICompositionAdapter("view/minimap", secondarySurface, admission);

        var input = new UIInputSnapshot(InputSnapshot.empty);
        var letterbox = new Rect(80f, 45f, 1120f, 630f);
        var tint = new Color(1f, 0.9f, 0.8f, 0.75f);

        UICompositionSubmission first = primary.CaptureAndSubmit(input, letterbox, tint);
        Assert.Equal("view/game-main", first.viewID);
        Assert.Equal(1UL, first.version);
        Assert.Equal(letterbox, first.viewport);
        Assert.Equal(1f, first.scale);
        Assert.Equal(tint, first.color);
        Assert.Single(first.frame.meshUpdates);
        Assert.Single(first.frame.textureUpdates);
        Assert.Single(first.frame.commands);

        UICompositionSubmission secondView = secondary.CaptureAndSubmit(input);
        Assert.Equal("view/minimap", secondView.viewID);
        Assert.Equal(1UL, secondView.version);
        Assert.Equal(new Rect(0f, 0f, 320f, 180f), secondView.viewport);
        Assert.Equal(2f, secondView.scale);
        Assert.Equal(Color.WHITE, secondView.color);

        primarySurface.Resize(1280, 720, 2f);
        UICompositionSubmission resized = primary.CaptureAndSubmit(input);
        Assert.Equal(2UL, resized.version);
        Assert.Equal(new Rect(0f, 0f, 1280f, 720f), resized.viewport);
        Assert.Equal(2f, resized.scale);

        primary.Dispose();
        primary.Dispose();

        UICompositionRetirement retired = Assert.Single(admission.retirements);
        Assert.Equal("view/game-main", retired.viewID);
        Assert.Equal(3UL, retired.version);
        Assert.Empty(retired.frame.commands);
        Assert.Equal(2, retired.frame.releasedMeshes.Count);
        Assert.Equal(2, retired.frame.releasedTextures.Count);
        Assert.Throws<ObjectDisposedException>(() => primary.CaptureAndSubmit(input));

        secondary.Dispose();
        Assert.Equal(2, admission.retirements.Count);
        Assert.Equal("view/minimap", admission.retirements[1].viewID);
        Assert.Equal(2UL, admission.retirements[1].version);
        Assert.Single(admission.retirements[1].frame.releasedMeshes);
        Assert.Single(admission.retirements[1].frame.releasedTextures);
    }

    [Fact]
    public void FailedAdmissionDoesNotAdvanceVersionOrLeakState()
    {
        var backend = new FrameProducingBackend();
        using UIModule runtime = ModuleFixture.Start<UIModule>(
            backend,
            new Inno.Runtime.Contracts.RuntimeContent(new EmptyArtifacts(), () => Inno.References.ContentReadScope.empty)
        );

        var admission = new NeutralCompositionAdmission { failNextSubmit = true };
        var surface = new UIRenderSurface(runtime, new UIContextOptions("hud", 640, 360, 1f));
        using var adapter = new UICompositionAdapter("view/main", surface, admission);

        var input = new UIInputSnapshot(InputSnapshot.empty);
        Assert.Throws<InvalidOperationException>(() => adapter.CaptureAndSubmit(input));
        Assert.Equal(0UL, adapter.version);
        Assert.Empty(admission.submissions);

        admission.failNextSubmit = false;
        UICompositionSubmission published = adapter.CaptureAndSubmit(input);
        Assert.Equal(1UL, published.version);
        Assert.Equal(1UL, adapter.version);
        Assert.Single(admission.submissions);
    }

    [Fact]
    public void SubmissionAndRetirementValidateContracts()
    {
        var nonEmptyBuilder = new UIRenderFrameBuilder();
        nonEmptyBuilder.AddCommand(new UIDrawCommand(new UIMeshHandle(1), new UITextureHandle(1), false, default));
        UIRenderFrame drawFrame = nonEmptyBuilder.Build();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new UICompositionSubmission("view/a", 0UL, new Rect(0f, 0f, 100f, 100f), 1f, Color.WHITE, UIRenderFrame.empty)
        );
        Assert.Throws<ArgumentException>(
            () => new UICompositionSubmission("view/a", 1UL, new Rect(0f, 0f, 0f, 100f), 1f, Color.WHITE, UIRenderFrame.empty)
        );
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new UICompositionSubmission("view/a", 1UL, new Rect(0f, 0f, 100f, 100f), 0f, Color.WHITE, UIRenderFrame.empty)
        );
        Assert.Throws<ArgumentException>(() => new UICompositionRetirement("view/a", 1UL, drawFrame));
    }

    private sealed class NeutralCompositionAdmission : IUICompositionAdmission
    {
        public List<UICompositionSubmission> submissions { get; } = [];
        public List<UICompositionRetirement> retirements { get; } = [];
        public bool failNextSubmit { get; set; }

        public void Submit(UICompositionSubmission submission)
        {
            if (failNextSubmit)
            {
                throw new InvalidOperationException("Simulated admission rejection.");
            }
            submissions.Add(submission);
        }

        public void Retire(UICompositionRetirement retirement) => retirements.Add(retirement);
    }

    private sealed class EmptyArtifacts : IAssetArtifactLookup
    {
        public ArtifactLease AcquireArtifact(
            Guid persistentID,
            string outputName
        ) => throw new InvalidOperationException("No artifacts.");

        public bool TryGetArtifact(
            Guid persistentID,
            string outputName,
            out AssetArtifactInfo? artifact
        ) {
            artifact = null;
            return false;
        }
    }

    private sealed class FrameProducingBackend : IUIBackend
    {
        private ulong m_nextContext = 1;
        private ulong m_nextMesh = 1;
        private ulong m_nextTexture = 1;

        public string implementationID => "tests.ui.neutral";

        public UIBackendCapabilities capabilities { get; } = new(
            [new UIDocumentLanguageID("inno.ui-language.rml")],
            false
        );

        public bool HasElementAtPoint(
            UIContextHandle context,
            Vector2 position
        ) => false;

        public UIContextHandle CreateContext(UIContextOptions options) => new(m_nextContext++);

        public void DestroyContext(UIContextHandle context) {}

        public void SetViewport(
            UIContextHandle context,
            int width,
            int height,
            float density
        ) {}

        public void RegisterFont(UIFontRegistration font) {}

        public void RegisterTexture(
            UIContextHandle context,
            string source,
            UITextureData texture,
            UIDocumentHandle document = default
        ) {}

        public UIDocumentHandle LoadDocument(
            UIContextHandle context,
            UIDocumentSource source
        ) => new(1);

        public void ShowDocument(
            UIContextHandle context,
            UIDocumentHandle document
        ) {}

        public void HideDocument(
            UIContextHandle context,
            UIDocumentHandle document
        ) {}

        public void CloseDocument(
            UIContextHandle context,
            UIDocumentHandle document
        ) {}

        public bool SetText(
            UIContextHandle context,
            UIDocumentHandle document,
            string elementID,
            string text
        ) => true;

        public bool SetContent(
            UIContextHandle context,
            UIDocumentHandle document,
            string elementID,
            UIDocumentFragment fragment
        ) => true;

        public bool SetAttribute(
            UIContextHandle context,
            UIDocumentHandle document,
            string elementID,
            string name,
            string value
        ) => true;

        public bool SetClass(
            UIContextHandle context,
            UIDocumentHandle document,
            string elementID,
            string className,
            bool active
        ) => true;

        public void Update(
            UIContextHandle context,
            UIInputSnapshot input,
            Action<int>? consume = null
        ) {}

        public UIRenderFrame Render(UIContextHandle context)
        {
            var mesh = new UIMeshHandle(m_nextMesh++);
            var texture = new UITextureHandle(m_nextTexture++);
            var builder = new UIRenderFrameBuilder();
            UIVertex[] vertices =
            [
                new UIVertex(0f, 0f, 0f, 0f, 0xFFFF_FFFFu),
                new UIVertex(10f, 0f, 1f, 0f, 0xFFFF_FFFFu),
                new UIVertex(0f, 10f, 0f, 1f, 0xFFFF_FFFFu)
            ];
            builder.AddMeshUpdate(mesh, 1UL, vertices, [0u, 1u, 2u]);
            builder.AddTextureUpdate(texture, 1UL, 1, 1, [255, 255, 255, 255]);
            builder.AddCommand(new UIDrawCommand(mesh, texture, false, default));
            return builder.Build();
        }

        public IReadOnlyList<UIEvent> DrainEvents(UIContextHandle context) => [];

        public void Dispose() {}
    }
}
