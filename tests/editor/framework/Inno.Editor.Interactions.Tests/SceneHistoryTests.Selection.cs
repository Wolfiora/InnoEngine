using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Interactions.Tests;

public sealed partial class SceneHistoryTests
{
    [Fact]
    public async Task BatchPropertyEditPreservesIndependentBeforeValuesInOneUndo()
    {
        GameScene scene = CreateScene();
        HistoryComponent first = scene.CreateObject("First").AddComponent<HistoryComponent>();
        HistoryComponent second = scene.CreateObject("Second").AddComponent<HistoryComponent>();
        first.value = 12;
        second.value = 34;
        Assert.Equal(SceneEditStatus.Applied, (await SetSelectionProperty(first, second, "value", "42")).status);
        Assert.Equal(42, first.value);
        Assert.Equal(42, second.value);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(12, first.value);
        Assert.Equal(34, second.value);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(42, first.value);
        Assert.Equal(42, second.value);
    }

    [Fact]
    public async Task BatchAxisEditPreservesUneditedComponentsIncludingEqualPrimarySamples()
    {
        GameScene scene = CreateScene();
        Transform first = scene.CreateObject("First").transform;
        Transform second = scene.CreateObject("Second").transform;
        first.localPosition = new(1, 2, 3);
        second.localPosition = new(4, 5, 6);
        Assert.Equal(
            SceneEditStatus.Applied,
            (await SetSelectionProperty(
                first,
                second,
                "localPosition",
                """{"x":9,"y":2,"z":3}""",
                "x"
            )).status
        );
        Assert.Equal(new Vector3(9, 5, 6), second.localPosition);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(new Vector3(4, 5, 6), second.localPosition);
        Assert.Equal(
            SceneEditStatus.Applied,
            (await SetSelectionProperty(
                first,
                second,
                "localPosition",
                """{"x":1,"y":2,"z":3}""",
                "x"
            )).status
        );
        Assert.Equal(new Vector3(1, 5, 6), second.localPosition);
        Assert.Equal(
            SceneEditStatus.Rejected,
            (await SetSelectionProperty(
                first,
                second,
                "localPosition",
                """{"x":0,"y":0,"z":0}""",
                "notAComponent"
            )).status
        );
        Assert.Equal(new Vector3(1, 2, 3), first.localPosition);
    }

    [Fact]
    public async Task LaterBatchSetterFailureRestoresAllEarlierTargets()
    {
        GameScene scene = CreateScene();
        BatchValidationComponent first = scene.CreateObject("First").AddComponent<BatchValidationComponent>();
        BatchValidationComponent second = scene.CreateObject("Second").AddComponent<BatchValidationComponent>();
        first.value = 12;
        second.value = 34;
        second.rejectAnswer = true;
        Assert.Equal(SceneEditStatus.Fault, (await SetSelectionProperty(first, second, "value", "42")).status);
        Assert.Equal(12, first.value);
        Assert.Equal(34, second.value);
        Assert.False(m_runtime.interactions.history.canUndo);
    }

    private ValueTask<SceneEditResult> SetSelectionProperty(
        EngineObject first,
        EngineObject second,
        string name,
        string json,
        string? componentName = null
    ) {
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        EditorObjectReference source = EditorObjectReference.Capture(first);
        ScenePropertySnapshot property = queries.GetProperties(source).Single(item => item.inspection.name == name);
        return m_edits.SetPropertiesAsync(
            [queries.FindHierarchyTarget(source)!, queries.FindHierarchyTarget(EditorObjectReference.Capture(second))!],
            [new ScenePropertyAssignment {
                property = name,
                valueContract = property.contracts[0].contract,
                json = json,
                componentName = componentName
            }]
        );
    }

    private SceneObjectSnapshot Snapshot(EngineObject target)
        => GetModule<SceneQueries>(m_runtime).FindHierarchyTarget(EditorObjectReference.Capture(target))!;

    private ValueTask<SceneEditResult> SetProperty(
        EngineObject target,
        string name,
        string json
    ) {
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        ScenePropertySnapshot property = queries
            .GetProperties(EditorObjectReference.Capture(target))
            .Single(item => item.inspection.name == name);
        return m_edits.SetPropertiesAsync([queries.FindHierarchyTarget(property.target)!], [new ScenePropertyAssignment
        {
            property = property.inspection.name,
            valueContract = property.contracts[0].contract,
            expectedJson = property.json,
            json = json
        }]);
    }

    private static string ReferenceJson(EditorObjectReference reference)
        => JsonSerializer.Serialize(
            FormattableString.Invariant(
                $"scene/{reference.runtimeIdentity.domainID.value}/{reference.runtimeIdentity.runtimeID}/{reference.persistentID:D}"
            )
        );

    [Fact]
    public void BatchDeleteNormalizesSelectedAncestorsAndRestoresEverySubtree()
    {
        GameScene scene = CreateScene();
        GameObject root = scene.CreateObject("Root");
        GameObject child = scene.CreateObject("Child");
        GameObject other = scene.CreateObject("Other");
        child.transform.SetParent(root.transform);
        Guid rootID = root.identity.persistentID;
        Guid childID = child.identity.persistentID;
        Guid otherID = other.identity.persistentID;
        EditorActionResult deleted = m_runtime.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.DELETE_GAME_OBJECT,
                [EditorObjectReference.Capture(child), EditorObjectReference.Capture(root), EditorObjectReference.Capture(other)]
            )
        );
        Assert.True(deleted.succeeded, deleted.message);
        Assert.Null(IdentityAllocator.current.Get<GameObject>(rootID));
        Assert.Null(IdentityAllocator.current.Get<GameObject>(childID));
        Assert.Null(IdentityAllocator.current.Get<GameObject>(otherID));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        GameObject restoredRoot = Assert.IsType<GameObject>(IdentityAllocator.current.Get<GameObject>(rootID));
        GameObject restoredChild = Assert.IsType<GameObject>(IdentityAllocator.current.Get<GameObject>(childID));
        Assert.Same(restoredRoot.transform, restoredChild.transform.parent);
        Assert.NotNull(IdentityAllocator.current.Get<GameObject>(otherID));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(IdentityAllocator.current.Get<GameObject>(rootID));
    }

    [Fact]
    public async Task BatchMovePreservesRootOrderAndRestoresIndependentPlacements()
    {
        GameScene scene = CreateScene();
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        GameObject destination = scene.CreateObject("Destination");
        GameObject child = scene.CreateObject("Child");
        child.transform.SetParent(first.transform);
        EditorObjectReference sceneReference = EditorObjectReference.Capture(scene);
        EditorObjectReference firstReference = EditorObjectReference.Capture(first);
        EditorObjectReference childReference = EditorObjectReference.Capture(child);
        EditorObjectReference secondReference = EditorObjectReference.Capture(second);
        EditorObjectReference destinationReference = EditorObjectReference.Capture(destination);
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        Assert.True(
            (await m_edits.MoveGameObjectsAsync(
                [
                    queries.FindHierarchyTarget(firstReference)!,
                    queries.FindHierarchyTarget(childReference)!,
                    queries.FindHierarchyTarget(secondReference)!
                ],
                queries.FindHierarchyTarget(destinationReference)!,
                ScenePlacement.Inside
            )).succeeded
        );
        Assert.Same(destination.transform, first.transform.parent);
        Assert.Same(destination.transform, second.transform.parent);
        Assert.Same(first.transform, child.transform.parent);
        Assert.Equal(0, first.transform.siblingIndex);
        Assert.Equal(1, second.transform.siblingIndex);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Null(first.transform.parent);
        Assert.Null(second.transform.parent);
        Assert.Same(first.transform, child.transform.parent);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Same(destination.transform, second.transform.parent);
        Assert.Equal(
            SceneEditStatus.Rejected,
            (await m_edits.MoveGameObjectsAsync(
                [queries.FindHierarchyTarget(destinationReference)!],
                queries.FindHierarchyTarget(childReference)!,
                ScenePlacement.Inside
            )).status
        );
        Assert.Same(destination.transform, first.transform.parent);
    }
}
