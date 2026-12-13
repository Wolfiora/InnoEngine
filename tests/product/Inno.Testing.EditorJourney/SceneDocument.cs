using System;
using System.Linq;
using System.Threading.Tasks;

namespace Inno.Testing.EditorJourney;

/// <summary>
/// Keeps persistent identities across history restoration while rebinding addresses in the current world.
/// </summary>
internal sealed class SceneDocument(EditorSession session)
{
    internal Target scene { get; private set; } = null!;
    internal Target first { get; private set; } = null!;
    internal Target second { get; private set; } = null!;

    internal async Task CreateAsync(
        string name,
        string prefix
    ) {
        scene = await session.CreateAsync("scene/create-scene");
        first = await session.CreateAsync("scene/create-game-object", null, scene);
        second = await session.CreateAsync("scene/create-game-object", null, scene);
        await session.BatchAsync("Name scene and objects", [
            new Command("scene/rename", name, scene),
            new Command("scene/rename", prefix + " First", first),
            new Command("scene/rename", prefix + " Second", second)
        ]);
    }

    internal async Task RebindAsync(Target current)
    {
        if (current.persistentID != scene.persistentID)
        {
            throw new InvalidOperationException("The active scene lost its persistent identity.");
        }
        SceneItem[] items = await session.QueryAsync<SceneItem[]>("scene/objects", current);
        first = items.Single(item => item.reference.persistentID == first.persistentID).reference;
        second = items.Single(item => item.reference.persistentID == second.persistentID).reference;
        scene = current;
    }

    internal async Task VerifySavedAsync()
    {
        SceneItem[] scenes = await session.QueryAsync<SceneItem[]>("scene/scenes");
        if (scenes.Single(item => item.reference == scene).isDirty != false)
        {
            throw new InvalidOperationException("The saved scene must report a clean document.");
        }
    }
}

internal sealed record Panel(
    string id,
    bool isOpen,
    bool isClosing,
    bool isAvailable
);

internal sealed record Selection(
    ulong version,
    Target[] references
);

internal sealed record SceneItem(
    Target reference,
    Guid typeID,
    string typeName,
    string name,
    bool isMissing,
    bool? isEnabled,
    bool? isDirty
);
