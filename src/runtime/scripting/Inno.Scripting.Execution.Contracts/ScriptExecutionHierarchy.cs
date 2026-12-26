using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;

namespace Inno.Scripting.Execution;

/// <summary>
/// One immutable baseline captured inside the main Play world.
/// </summary>
/// <param name="identity">
/// The exact worker generation whose runtime identities appear in the baseline.
/// </param>
/// <param name="sequence">
/// The positive publication sequence in the bound worker generation.
/// </param>
/// <param name="activeSceneID">
/// The selected scene identity, if any.
/// </param>
/// <param name="scenes">
/// The immutable scene collection in world order.
/// </param>
public sealed record ScriptExecutionHierarchy(
    ScriptExecutionIdentity identity,
    long sequence,
    Guid? activeSceneID,
    ImmutableArray<ScriptExecutionHierarchyScene> scenes
) {
    /// <summary>
    /// Caps the number of GameObjects in a hierarchy baseline.
    /// </summary>
    public const int OBJECT_LIMIT = 16 * 1024;

    /// <summary>
    /// Caps the combined number of component and system descriptions in one baseline.
    /// </summary>
    public const int MEMBER_LIMIT = 32 * 1024;

    internal const int BYTE_LIMIT = 16 * 1024 * 1024;

    /// <summary>
    /// Gets the module schedule reported with the worker generation baseline.
    /// </summary>
    public ImmutableArray<ScriptExecutionModuleInfo> modules { get; init; } = [];

    /// <summary>
    /// Returns changed objects for a scene when the caller holds the immediately preceding publication.
    /// The current object order includes removals when the order changed.
    /// </summary>
    /// <param name="previous">
    /// Previous publication sequence in the same generation.
    /// </param>
    /// <param name="scene">
    /// Exact scene address.
    /// </param>
    /// <param name="objects">
    /// Only new or changed object records.
    /// </param>
    /// <param name="reordered">
    /// Whether to reconcile the ordered list of object identities.
    /// </param>
    /// <returns>
    /// False when a complete baseline is required.
    /// </returns>
    public bool TryGetChanges(
        long previous,
        ScriptExecutionSceneTarget scene,
        out ImmutableArray<ScriptExecutionHierarchyObject> objects,
        out bool reordered
    ) {
        objects = [];
        reordered = false;
        if (delta is null || delta.baseSequence != previous)
        {
            return false;
        }
        foreach (var change in delta.scenes)
        {
            if (change.scene.scene == scene)
            {
                objects = change.objects;
                reordered = !change.objectOrder.IsDefault;
                break;
            }
        }
        return true;
    }

    internal ScriptExecutionHierarchyDelta? delta { get; init; }

    internal static ScriptExecutionHierarchy Decode(
        ReadOnlySpan<byte> bytes,
        ScriptExecutionIdentity identity
    ) => Validate(JsonSerializer.Deserialize(bytes, SceneEditJsonContext.Default.ScriptExecutionHierarchy), identity);

    internal static ScriptExecutionHierarchy Validate(
        ScriptExecutionHierarchy? snapshot,
        ScriptExecutionIdentity identity
    ) {
        if (snapshot is null || snapshot.identity != identity || snapshot.sequence <= 0 || snapshot.scenes.IsDefault
            || snapshot.scenes.Length > ScriptExecutionSceneSet.SCENE_LIMIT
        ) {
            throw new InvalidDataException("The hierarchy baseline is malformed.");
        }

        var persistentIDs = new HashSet<Guid>();
        var runtimeIDs = new HashSet<int>();
        int remaining = OBJECT_LIMIT;
        int membersRemaining = MEMBER_LIMIT;
        bool foundActive = snapshot.activeSceneID is null;
        foreach (ScriptExecutionHierarchyScene scene in snapshot.scenes)
        {
            if (scene is null || scene.name is null || scene.objects.IsDefault || scene.objects.Length > remaining
                || !Register(scene.scene.scene) || !RegisterMembers(scene.systems)
            ) {
                throw new InvalidDataException("The hierarchy scene is malformed.");
            }
            remaining -= scene.objects.Length;
            foundActive |= snapshot.activeSceneID == scene.scene.scene.persistentID;

            var members = new HashSet<ScriptExecutionSceneTarget>();
            foreach (ScriptExecutionHierarchyObject item in scene.objects)
            {
                if (!Register(item.target) || item.name is null || item.tag is null || item.index < 0
                    || !RegisterMembers(item.components)
                ) {
                    throw new InvalidDataException("The hierarchy object is malformed.");
                }
                members.Add(item.target);
            }
            ValidateTree(scene.objects, members);
        }
        if (!foundActive)
        {
            throw new InvalidDataException("The active scene is absent from the hierarchy.");
        }
        return snapshot;

        bool Register(ScriptExecutionSceneTarget target)
            => target.persistentID != Guid.Empty && target.runtimeID > 0
               && persistentIDs.Add(target.persistentID) && runtimeIDs.Add(target.runtimeID);

        bool RegisterMembers(ImmutableArray<ScriptExecutionHierarchyMember> members)
        {
            if (members.IsDefault || members.Length > membersRemaining)
            {
                return false;
            }
            membersRemaining -= members.Length;
            foreach (ScriptExecutionHierarchyMember member in members)
            {
                if (member.typeID == Guid.Empty || string.IsNullOrWhiteSpace(member.typeName) || !Register(member.target))
                {
                    return false;
                }
            }
            return true;
        }
    }

    private static void ValidateTree(
        ImmutableArray<ScriptExecutionHierarchyObject> objects,
        HashSet<ScriptExecutionSceneTarget> members
    ) {
        var groups = new Dictionary<int, List<int>>();
        var occupied = new HashSet<(int parent, int index)>();
        foreach (ScriptExecutionHierarchyObject item in objects)
        {
            if (item.parent is { } target && !members.Contains(target))
            {
                throw new InvalidDataException("The hierarchy object has no parent in its scene.");
            }
            int parent = item.parent?.runtimeID ?? 0;
            if (!occupied.Add((parent, item.index)))
            {
                throw new InvalidDataException("The hierarchy has duplicate sibling positions.");
            }
            if (!groups.TryGetValue(parent, out List<int>? children))
            {
                children = [];
                groups.Add(parent, children);
            }
            children.Add(item.target.runtimeID);
        }
        foreach ((int parent, int index) in occupied)
        {
            if (index >= groups[parent].Count)
            {
                throw new InvalidDataException("The hierarchy has a missing sibling position.");
            }
        }

        var pending = new Queue<int>();
        pending.Enqueue(0);
        int visited = 0;
        while (pending.TryDequeue(out int parent))
        {
            if (groups.TryGetValue(parent, out List<int>? children))
            {
                foreach (int child in children)
                {
                    pending.Enqueue(child);
                    visited++;
                }
            }
        }
        if (visited != objects.Length)
        {
            throw new InvalidDataException("The hierarchy contains a parent cycle.");
        }
    }
}

/// <summary>
/// One linked GameObject in a worker's hierarchy snapshot.
/// </summary>
/// <param name="target">
/// The exact GameObject within the addressed worker generation.
/// </param>
/// <param name="parent">
/// Its exact parent, if any.
/// </param>
/// <param name="name">
/// The captured display name.
/// </param>
/// <param name="index">
/// Its position among siblings.
/// </param>
/// <param name="isEnabled">
/// Whether the object itself is active.
/// </param>
/// <param name="tag">
/// The captured object tag.
/// </param>
/// <param name="layerIndex">
/// The captured index of its layer.
/// </param>
/// <param name="components">
/// The ordered component descriptions.
/// </param>
public readonly record struct ScriptExecutionHierarchyObject(
    ScriptExecutionSceneTarget target,
    ScriptExecutionSceneTarget? parent,
    string name,
    int index,
    bool isEnabled,
    string tag,
    int layerIndex,
    ImmutableArray<ScriptExecutionHierarchyMember> components
);

/// <summary>
/// One component or system described without retaining its live instance or CLR type.
/// </summary>
/// <param name="target">
/// The member's exact address in the captured worker generation.
/// </param>
/// <param name="typeID">
/// The declared stable type identity, including for absent types.
/// </param>
/// <param name="typeName">
/// The qualified type name for display.
/// </param>
/// <param name="isMissing">
/// Whether a placeholder represents an unavailable type.
/// </param>
/// <param name="isEnabled">
/// The explicit enabled flag, or null if the member cannot be enabled.
/// </param>
public readonly record struct ScriptExecutionHierarchyMember(
    ScriptExecutionSceneTarget target,
    Guid typeID,
    string typeName,
    bool isMissing,
    bool? isEnabled
);

/// <summary>
/// One published scene and the ordered collection of its hierarchy objects.
/// </summary>
/// <param name="scene">
/// The exact scene and its observed hierarchy revision.
/// </param>
/// <param name="name">
/// The captured scene name.
/// </param>
/// <param name="objects">
/// The immutable object collection.
/// </param>
/// <param name="systems">
/// The ordered systems owned by the scene.
/// </param>
/// <param name="elementRevision">
/// The scene-local collection revision for component and system edits.
/// </param>
public sealed record ScriptExecutionHierarchyScene(
    ScriptExecutionSceneRevision scene,
    string name,
    ImmutableArray<ScriptExecutionHierarchyObject> objects,
    ImmutableArray<ScriptExecutionHierarchyMember> systems,
    ulong elementRevision
);
