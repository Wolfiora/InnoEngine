using System;
using System.Collections.Generic;
using Xunit;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void NativeDocumentInspectorRequiresBothRegistrationsAndRetiresWithTheProvider()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        IEditorDocumentService documents = interactions.documents;
        AssetPath path = AssetPath.Project("Assets/Example.ispriteatlas2d");
        Guid assetID = Guid.NewGuid();
        Assert.Null(interactions.OpenDocumentInspector(typeof(ExactInspectorTarget), path, assetID, () => true));

        var provider = new TestDocumentProvider();
        using IDisposable lease = documents.RegisterProvider(provider);
        Assert.Null(interactions.OpenDocumentInspector(typeof(string), path, assetID, () => true));
        Assert.Null(interactions.OpenDocumentInspector(typeof(ExactInspectorTarget), path, assetID, () => false));
        Assert.Empty(documents.documents);
        Assert.Equal(0, provider.openCount);

        var (content, documentID) = interactions.OpenDocumentInspector(typeof(ExactInspectorTarget), path, assetID, () => true)!.Value;
        EditorDocumentContext document = Assert.Single(documents.documents);
        Assert.Equal(document.documentID, documentID);
        Assert.Equal(assetID, document.assetID);
        Assert.Equal(path.ToString(), document.assetPath);
        Assert.Equal(1, provider.openCount);
        content.Present(text => Assert.Equal($"Native layout: {path} ({documentID})", text), (
            _,
            _
        ) => throw new InvalidOperationException());
        Assert.True(interactions.AdvancePropertyDrawer(content));

        lease.Dispose();
        Assert.False(interactions.AdvancePropertyDrawer(content));
        Assert.Null(interactions.OpenDocumentInspector(typeof(ExactInspectorTarget), path, assetID, () => true));
        Assert.Same(document, Assert.Single(documents.documents));
    }

    [Fact]
    public void InspectorUsesExactThenInheritedRegistrationAndRetiresClosedTargets()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        var target = new EditorInspectorTarget(moduleID: "test.inspector");
        bool current = true;
        EditorPanelContent exact = Assert.IsType<EditorPanelContent>(
            interactions.OpenInspector(typeof(ExactInspectorTarget), target, () => current)
        );
        EditorPanelContent inherited = Assert.IsType<EditorPanelContent>(
            interactions.OpenInspector(typeof(InheritedInspectorTarget), target, () => current)
        );
        exact.Present(text => Assert.Equal("Exact layout", text), (
            _,
            _
        ) => throw new InvalidOperationException());
        inherited.Present(text => Assert.Equal("Inherited layout", text), (
            _,
            _
        ) => throw new InvalidOperationException());
        current = false;
        Assert.False(interactions.AdvancePropertyDrawer(exact));
        Assert.False(interactions.AdvancePropertyDrawer(inherited));
        Assert.Null(interactions.OpenInspector(typeof(ExactInspectorTarget), target, () => current));
    }

    [Fact]
    public void CustomInspectorViewQueuesEditsAndUnmountsWhenGenerationChanges()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        var target = new EditorInspectorTarget(moduleID: "test.inspector");
        EditorPanelContent content = Assert.IsType<EditorPanelContent>(
            interactions.OpenInspector(typeof(CustomViewInspectorTarget), target, () => true)
        );
        int edits = 0;
        int unmounts = 0;
        Action<Action>? submit = null;
        content.Present(
            _ => {},
            (
                _,
                _
            ) => {},
            (
                _,
                _,
                _,
                _,
                _
            ) => {},
            (
                type,
                create,
                queue
            ) =>
            {
                Assert.Equal(typeof(object), type);
                Assert.NotNull(create(queue));
                submit = queue;
                return () => unmounts++;
            }
        );
        Assert.NotNull(submit);
        submit(() => edits++);
        Assert.Equal(0, edits);
        Assert.True(interactions.AdvancePropertyDrawer(content));
        Assert.Equal(1, edits);

        submit(() => edits++);
        m_types.Rebuild();
        Assert.Equal(1, unmounts);
        submit(() => edits++);
        Assert.False(interactions.AdvancePropertyDrawer(content));
        Assert.Equal(1, edits);
        interactions.ClosePropertyDrawer(content);
        Assert.Equal(1, unmounts);
    }

    [Fact]
    public void PropertyDrawerUsesSharedHistoryAndRetiresOldControls()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        var reference = new EditorObjectReference(new RuntimeIdentity(m_identities.domainID, int.MaxValue), Guid.NewGuid());
        Assert.False(interactions.TryResolveIdentity(reference.runtimeIdentity, out _));
        var target = new EditorInspectorTarget(reference: reference);
        Guid typeID = m_types.GetTypeRef(typeof(SelectionQueueTarget)).stableID;
        Assert.Null(interactions.ResolveDeclaredType(Guid.NewGuid()));
        bool current = true;
        EditorPanelContent? Open(
            string property,
            string value
        ) {
            Type type = Assert.IsAssignableFrom<Type>(interactions.ResolveDeclaredType(typeID));
            return interactions.OpenPropertyDrawer(
                type,
                target,
                property,
                value,
                _ => interactions.Execute(new EditorActionRequest("tests/owned-history")),
                () => current
            );
        }
        Assert.Null(Open("other", "0"));
        EditorPanelContent first = Assert.IsType<EditorPanelContent>(Open("value", "0"));
        Action firstClick = ObserveClick(first);
        firstClick();
        Assert.Equal(0, interactions.GetHistory().undoCount);
        Assert.True(interactions.AdvancePropertyDrawer(first));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        firstClick();
        interactions.ClosePropertyDrawer(first);
        firstClick();
        Assert.False(interactions.AdvancePropertyDrawer(first));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        EditorPanelContent second = Assert.IsType<EditorPanelContent>(Open("value", "1"));
        Action secondClick = ObserveClick(second);
        secondClick();
        m_types.Rebuild();
        secondClick();
        Assert.False(interactions.AdvancePropertyDrawer(second));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        EditorPanelContent third = Assert.IsType<EditorPanelContent>(Open("value", "1"));
        Assert.NotSame(second, third);
        ObserveClick(third)();
        current = false;
        Assert.False(interactions.AdvancePropertyDrawer(third));
        Assert.Equal(1, interactions.GetHistory().undoCount);
    }

    [Fact]
    public void PropertyDrawerSubmitsToTheOwnerOnlyWhileTheTargetIsCurrent()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        var target = new EditorInspectorTarget(moduleID: "test.module");
        string? submitted = null;
        bool current = true;
        EditorPanelContent content = Assert.IsType<EditorPanelContent>(
            interactions.OpenPropertyDrawer(typeof(ExactInspectorTarget), target, "value", "0", value => submitted = value, () => current)
        );
        Assert.True(content.isPropertySection);
        Assert.Throws<InvalidOperationException>(content.UsePropertySection);

        Action click = ObserveClick(content);
        click();
        Assert.Null(submitted);
        Assert.True(interactions.AdvancePropertyDrawer(content));
        Assert.Equal("1", submitted);

        submitted = null;
        click();
        current = false;
        Assert.False(interactions.AdvancePropertyDrawer(content));
        Assert.Null(submitted);
    }

    [Fact]
    public void FailingDrawerRetiresAllItsOpenControlsAndStopsReopening()
    {
        IEditorInteractionHost interactions = m_runtime.interactions;
        var target = new EditorInspectorTarget(moduleID: "test.module");
        EditorPanelContent? Open(string value)
            => interactions.OpenPropertyDrawer(
                typeof(SelectionQueueTarget),
                target,
                "value",
                value,
                _ => interactions.Execute(new EditorActionRequest("tests/owned-history")),
                () => true
            );
        EditorPanelContent open = Assert.IsType<EditorPanelContent>(Open("0"));
        Action click = ObserveClick(open);
        click();
        Assert.Null(Open("failure"));
        click();
        Assert.False(interactions.AdvancePropertyDrawer(open));
        Assert.Equal(0, interactions.GetHistory().undoCount);
        Assert.Null(Open("0"));
    }

    [EditorPropertyDrawer(typeof(SelectionQueueTarget), "value")]
    private sealed class HistoryDrawer : EditorPropertyDrawer
    {
        protected override bool BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            string valueJson,
            Action<string> setValue
        ) {
            if (valueJson == "failure")
            {
                throw new InvalidOperationException("Drawer failed while building.");
            }
            content.AddButton("Click", () => setValue("1"));
            return true;
        }
    }

    /// <summary>
    /// Supplies the base registration for the exact and inherited targets.
    /// </summary>
    private abstract class InspectorTarget;

    private sealed class ExactInspectorTarget : InspectorTarget;

    private sealed class InheritedInspectorTarget : InspectorTarget;

    private sealed class CustomViewInspectorTarget;

    [EditorInspector(typeof(CustomViewInspectorTarget))]
    private sealed class CustomViewInspector : EditorInspector
    {
        protected override void BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            EditorContext context
        ) {
            content.AddPropertyRow("range");
            content.AddLabel("Custom layout");
            content.AddView(static _ => new object());
            content.AddPropertyRow("offset");
        }
    }

    [EditorInspector(typeof(InspectorTarget), includeDerived: true)]
    private sealed class InheritedInspector : EditorInspector
    {
        protected override void BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            EditorContext context
        ) => content.AddLabel("Inherited layout");
    }

    [EditorInspector(typeof(ExactInspectorTarget))]
    private sealed class ExactInspector : EditorInspector
    {
        protected override void BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            EditorContext context
        ) {
            if (target.isReadOnly)
            {
                Assert.Equal(Guid.Empty, target.documentID);
                content.AddLabel($"Read-only native layout: {target.assetPath}");
                return;
            }
            content.AddLabel(target.assetPath is { } path ? $"Native layout: {path} ({target.documentID})" : "Exact layout");
        }
    }

    [EditorPropertyDrawer(typeof(ExactInspectorTarget), "value")]
    private sealed class ValueDrawer : EditorPropertyDrawer
    {
        protected override bool BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            string valueJson,
            Action<string> setValue
        ) {
            content.UsePropertySection();
            content.AddButton("Click", () => setValue("1"));
            return true;
        }
    }
}
