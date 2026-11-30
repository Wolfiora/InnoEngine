using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using BGCS.Runtime;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Native.ImGui;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using NativeImGui = Inno.Native.ImGui.ImGui;
using NativeVector2 = Inno.Native.ImGui.ImVec2C;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

public sealed class InspectionPipelineTests : IDisposable
{
    private readonly string m_projectRoot = Path.Combine(Path.GetTempPath(), "InnoInspectionPipelineTests", Guid.NewGuid().ToString("N"));
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly LogRouter m_logs = new();
    private readonly EditorInteractionRuntime m_runtime;

    public InspectionPipelineTests()
    {
        Directory.CreateDirectory(m_projectRoot);
        m_modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(InspectionPipelineTests).Assembly) }
        );
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        m_runtime = new EditorInteractionRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_types,
            m_logs,
            [m_types, m_serialization]
        );
        m_runtime.Start();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        if (Directory.Exists(m_projectRoot))
        {
            Directory.Delete(m_projectRoot, recursive: true);
        }
    }

    [Fact]
    public unsafe void NestedControlsSubmitOneDetachedRootProposalWithoutCallingTheLiveSetter()
    {
        using var drawers = new PropertyDrawerRegistry(m_runtime.interactions, m_types, m_serialization, []);
        using var attributes = new InspectorAttributeDrawerRegistry(m_runtime.interactions, m_types, m_serialization, []);
        var edits = new ProposedEdits();
        var renderer = new SerializedPropertyRenderer(drawers, attributes, m_runtime.interactions, edits, m_logs);
        var owner = new ProposedPropertyOwner();
        SerializedProperty property = Assert.Single(m_serialization.GetProperties(owner));
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.CreateContext(null);
        try
        {
            NativeImGui.Raw.GetIO()->IniFilename = null;
            using var uiSession = new EditorUI();
            using IDisposable uiScope = uiSession.Enter();
            DrawPropertyFrame(renderer, m_runtime.context, owner, property, uiSession.widgets.CommitEdits);
            Assert.Equal(1, owner.value.number.value);
            Assert.Equal(1, edits.captures);
            Assert.Equal(1, edits.proposals);
            Assert.Equal(7, edits.proposed!.number.value);
            Assert.Equal(0, m_runtime.interactions.GetHistory().transactionDepth);
        }
        finally
        {
            NativeImGui.Raw.DestroyContext(nativeContext);
        }
    }

    [Fact]
    public unsafe void InlineChildFailureIsConsumedAndReadonlyDisabledScopeRemainsBalanced()
    {
        EditorContext editor = m_runtime.context;
        using var drawers = new PropertyDrawerRegistry(m_runtime.interactions, m_types, m_serialization, []);
        using var attributes = new InspectorAttributeDrawerRegistry(
            m_runtime.interactions,
            m_types,
            m_serialization,
            []
        );
        var renderer = new SerializedPropertyRenderer(
            drawers,
            attributes,
            m_runtime.interactions,
            new NoopEditService(),
            m_logs
        );
        Assert.IsType<InlineParentDrawer>(drawers.Resolve(typeof(InlineParent)));
        var owner = new InlineOwner();
        SerializedProperty property = Assert.Single(m_serialization.GetProperties(owner));
        InlineParentDrawer.drewAfterFailure = false;
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.CreateContext(null);
        try
        {
            NativeImGui.Raw.GetIO()->IniFilename = null;
            using var uiSession = new EditorUI();
            using IDisposable uiScope = uiSession.Enter();
            ImGuiIO* io = NativeImGui.Raw.GetIO();
            io->DisplaySize = Unsafe.BitCast<Vector2, NativeVector2>(new Vector2(640f, 480f));
            io->DeltaTime = 1f / 60f;
            io->BackendFlags |= (int)ImGuiBackendFlags.RendererHasTextures;
            io->Fonts->RendererHasTextures = 1;
            float originalAlpha = NativeImGui.Raw.GetStyle()->Alpha;
            NativeImGui.NewFrame();
            using NativeStringLease nativeTestText0 = Utf8Codec.EncodeNullTerminated("Inline Property Test", allowsNull: false);
            _ = NativeImGui.Raw.Begin((sbyte*)nativeTestText0.pointer, null, 0);
            try
            {
                renderer.Draw(editor, owner, "owner", property);
                NativeImGui.TextUnformatted("Content after the failing inline child.");
            }
            finally
            {
                NativeImGui.End();
            }

            NativeImGui.Render();
            Assert.True(InlineParentDrawer.drewAfterFailure);
            Assert.Equal(originalAlpha, NativeImGui.Raw.GetStyle()->Alpha);
        }
        finally
        {
            NativeImGui.Raw.DestroyContext(nativeContext);
        }
    }

    [Fact]
    public unsafe void PanelWindowFailureStillEndsTheWindowAndAllowsLaterContent()
    {
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.CreateContext(null);
        try
        {
            NativeImGui.Raw.GetIO()->IniFilename = null;
            using var uiSession = new EditorUI();
            using IDisposable uiScope = uiSession.Enter();
            PrepareNativeFrame();
            bool isOpen = true;
            Assert.Throws<InvalidOperationException>(
                () => EditorUI.current.widgets.PanelWindow(
                    "Throwing Panel",
                    ref isOpen,
                    static () => throw new InvalidOperationException("panel")
                )
            );
            using NativeStringLease nativeTestText1 = Utf8Codec.EncodeNullTerminated("Content After Panel Failure", allowsNull: false);
            _ = NativeImGui.Raw.Begin((sbyte*)nativeTestText1.pointer, null, 0);
            NativeImGui.TextUnformatted("Still drawing.");
            NativeImGui.End();
            NativeImGui.Render();
        }
        finally
        {
            NativeImGui.Raw.DestroyContext(nativeContext);
        }
    }

    [Fact]
    public unsafe void TextEditStateIsScopedByRendererOwnerAndPropertyPath()
    {
        EditorContext editor = m_runtime.context;
        using var drawers = new PropertyDrawerRegistry(m_runtime.interactions, m_types, m_serialization, []);
        using var attributes = new InspectorAttributeDrawerRegistry(
            m_runtime.interactions,
            m_types,
            m_serialization,
            []
        );
        var firstRenderer = new SerializedPropertyRenderer(
            drawers,
            attributes,
            m_runtime.interactions,
            new NoopEditService(),
            m_logs
        );
        var secondRenderer = new SerializedPropertyRenderer(
            drawers,
            attributes,
            m_runtime.interactions,
            new NoopEditService(),
            m_logs
        );
        var firstOwner = new TextStateOwner
        {
            value = new TextStateValue("First")
        };
        var secondOwner = new TextStateOwner
        {
            value = new TextStateValue("Second")
        };
        SerializedProperty firstProperty = Assert.Single(m_serialization.GetProperties(firstOwner));
        SerializedProperty secondProperty = Assert.Single(m_serialization.GetProperties(secondOwner));
        TextStateDrawer.observations.Clear();
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.CreateContext(null);
        try
        {
            NativeImGui.Raw.GetIO()->IniFilename = null;
            using var uiSession = new EditorUI();
            using IDisposable uiScope = uiSession.Enter();
            DrawPropertyFrame(firstRenderer, editor, firstOwner, firstProperty);
            DrawPropertyFrame(firstRenderer, editor, firstOwner, firstProperty);
            DrawPropertyFrame(firstRenderer, editor, secondOwner, secondProperty);
            DrawPropertyFrame(secondRenderer, editor, firstOwner, firstProperty);
        }
        finally
        {
            NativeImGui.Raw.DestroyContext(nativeContext);
        }

        Assert.Equal(["First:<new>", "First:First", "Second:<new>", "First:<new>"], TextStateDrawer.observations);
    }

    [Fact]
    public unsafe void PresentationAttributesComposeAndCustomDrawersRemainExtensible()
    {
        EditorContext editor = m_runtime.context;
        using var drawers = new PropertyDrawerRegistry(m_runtime.interactions, m_types, m_serialization, []);
        using var attributes = new InspectorAttributeDrawerRegistry(
            m_runtime.interactions,
            m_types,
            m_serialization,
            []
        );
        var renderer = new SerializedPropertyRenderer(
            drawers,
            attributes,
            m_runtime.interactions,
            new NoopEditService(),
            m_logs
        );
        var owner = new AttributeOwner();
        SerializedProperty property = Assert.Single(
            m_serialization.GetProperties(owner),
            static candidate => candidate.name == nameof(AttributeOwner.value)
        );
        AttributeValueDrawer.observations.Clear();
        ProbeInspectorAttributeDrawer.observations.Clear();
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.CreateContext(null);
        try
        {
            NativeImGui.Raw.GetIO()->IniFilename = null;
            using var uiSession = new EditorUI();
            using IDisposable uiScope = uiSession.Enter();
            DrawPropertyFrame(renderer, editor, owner, property);
            Assert.Empty(AttributeValueDrawer.observations);
            Assert.Equal(["update:Friendly Value:False:2:8"], ProbeInspectorAttributeDrawer.observations);
            owner.showValue = true;
            DrawPropertyFrame(renderer, editor, owner, property);
        }
        finally
        {
            NativeImGui.Raw.DestroyContext(nativeContext);
        }

        Assert.Equal(
            ["update:Friendly Value:False:2:8", "update:Friendly Value:False:2:8", "before", "after"],
            ProbeInspectorAttributeDrawer.observations
        );
        Assert.Equal(["Friendly Value:False:2:8"], AttributeValueDrawer.observations);
    }

    private static unsafe void PrepareNativeFrame()
    {
        ImGuiIO* io = NativeImGui.Raw.GetIO();
        io->DisplaySize = Unsafe.BitCast<Vector2, NativeVector2>(new Vector2(640f, 480f));
        io->DeltaTime = 1f / 60f;
        io->BackendFlags |= (int)ImGuiBackendFlags.RendererHasTextures;
        io->Fonts->RendererHasTextures = 1;
        NativeImGui.NewFrame();
    }

    private static unsafe void DrawPropertyFrame(
        SerializedPropertyRenderer renderer,
        EditorContext editor,
        object owner,
        SerializedProperty property,
        Action? afterDraw = null
    ) {
        PrepareNativeFrame();
        using NativeStringLease nativeTestText2 = Utf8Codec.EncodeNullTerminated("Text State Test", allowsNull: false);
        _ = NativeImGui.Raw.Begin((sbyte*)nativeTestText2.pointer, null, 0);
        try
        {
            renderer.Draw(editor, owner, "owner", property);
            afterDraw?.Invoke();
        }
        finally
        {
            NativeImGui.End();
        }

        NativeImGui.Render();
    }

    private sealed class ProposedEdits : IInspectionPropertyEditService
    {
        public int captures { get; private set; }

        public int proposals { get; private set; }

        public ProposedPropertyValue? proposed { get; private set; }

        public object? CreateDraft(
            object owner,
            string propertyName,
            object? value
        ) {
            captures++;
            return Assert.IsType<ProposedPropertyValue>(value) with {};
        }

        public bool ChangeProperty(
            object owner,
            string propertyName,
            object? value,
            string historyName,
            string? mergeKey,
            string? componentName
        ) {
            Assert.Equal(1, Assert.IsType<ProposedPropertyOwner>(owner).value.number.value);
            proposals++;
            proposed = Assert.IsType<ProposedPropertyValue>(value);
            return true;
        }
    }

    private sealed class NoopEditService : IInspectionPropertyEditService
    {
        public object? CreateDraft(
            object owner,
            string propertyName,
            object? value
        ) => value;

        /// <inheritdoc/>
        public bool ChangeProperty(
            object owner,
            string propertyName,
            object? value,
            string historyName,
            string? mergeKey,
            string? componentName
        ) => true;
    }
}

internal sealed record TextStateValue(string id);
