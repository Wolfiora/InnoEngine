using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Inno.Testing.EditorJourney;

/// <summary>
/// Drives Inspector and Hierarchy actions against the native Editor without loading a project assembly in the driver.
/// </summary>
internal sealed class WorkflowJourney(EditorSession session)
{
    private static readonly Guid TYPE_ID = new("e669c627-771a-4d3c-a09d-307dcd6b457e");
    private readonly List<string> m_verified = [];
    private readonly SceneDocument m_document = new(session);
    private Target m_component = null!;
    private Target m_duplicate = null!;

    internal async Task RunAsync(string directory)
    {
        await PrepareAsync();
        await VerifyAsync("Inspector and Hierarchy: mixed multi-selection, duplicate components");
        await CheckGesturesAsync();
        await VerifyAsync("Inspector: continuous edits, independent Undo/Redo and gesture cancellation");
        await CheckReferencesAsync();
        await VerifyAsync("Inspector: discrete booleans, assigned and unassigned references, stale commands");
        await CheckTransformsAsync();
        await VerifyAsync("Inspector: mixed transforms preserve unedited axes");
        await CheckOrderAsync();
        await VerifyAsync("Inspector: duplicate instance order, removal and identity-preserving restoration");
        await CheckRecoveryAsync();
        await VerifyAsync("Hierarchy and Inspector: atomic batch delete/recovery and failed mutation rollback");
        await ReopenAsync();
        await VerifyAsync("File Browser and Inspector: save, close, reopen and reference restoration");
        await CheckPlayAsync();
        await VerifyAsync("Game view: Play, frame advancement, Stop and restored Edit");
        File.WriteAllLines(Path.Combine(directory, "workflow-journey.tsv"), m_verified);
    }

    private async Task PrepareAsync()
    {
        foreach (string panel in new[] { "scene.inspector", "scene.hierarchy", "asset.file-browser" })
        {
            await session.ExecuteAsync("editor/open-panel", panel);
        }
        ComponentType[] types;
        do
        {
            types = await session.QueryAsync<ComponentType[]>("scene/types", arguments: "Component");
        }
        while (!types.Any(static type => type.typeID == TYPE_ID));
        Require(types.Single(static type => type.typeID == TYPE_ID).name == "WorkflowState", "The declared script type changed.");
        Target baseline = await session.CreateAsync("scene/create-scene");
        await session.ExecuteAsync("scene/rename", "UI Workflow Baseline", baseline);
        await session.ExecuteAsync("editor/save");
        await m_document.CreateAsync("UI Workflow Acceptance", "Workflow");
        Target first = await TransformAsync(m_document.first);
        Target second = await TransformAsync(m_document.second);
        Property position = await ReadAsync(first, "localPosition");
        await session.BatchAsync("Prepare mixed positions", [
            position.Assign(first, new Vector(0, 2, 3)),
            position.Assign(second, new Vector(0, 5, 6))
        ]);
        m_component = await session.CreateAsync("inspector/add-component", TYPE_ID, m_document.first);
        m_duplicate = await session.CreateAsync("inspector/add-component", TYPE_ID, m_document.first);
        await CheckComponentsAsync();
        await SelectAsync(m_document.first, m_document.second);
        Selection selection = await session.QueryAsync<Selection>("editor/selection");
        Require(selection.references.SequenceEqual([m_document.first, m_document.second]), "Drawing lost the multi-selection.");
        await SelectAsync(m_document.first);
    }

    private async Task CheckGesturesAsync()
    {
        Property number = await ReadAsync(m_component, "number");
        await session.GestureAsync("First drag", [
            number.Assign(m_component, 1),
            number.Assign(m_component, 2),
            number.Assign(m_component, 3)
        ]);
        await RequireNumberAsync(3);
        await session.ExecuteAsync("editor/undo");
        await RequireNumberAsync(0);
        await session.ExecuteAsync("editor/redo");
        await RequireNumberAsync(3);
        await session.GestureAsync("Second drag", [number.Assign(m_component, 7)]);
        await RequireNumberAsync(7);
        await session.ExecuteAsync("editor/undo");
        await RequireNumberAsync(3);
        await session.ExecuteAsync("editor/undo");
        await RequireNumberAsync(0);
        await session.ExecuteAsync("editor/redo");
        await session.ExecuteAsync("editor/redo");
        await RequireNumberAsync(7);
        await session.GestureAsync("Cancelled drag", [number.Assign(m_component, 99)], cancel: true);
        await RequireNumberAsync(7);
    }

    private async Task CheckReferencesAsync()
    {
        await session.ExecuteAsync("scene/set-enabled", false, m_document.first);
        await session.ExecuteAsync("scene/set-enabled", true, m_document.first);
        await session.ExecuteAsync("editor/undo");
        Require((await FirstAsync()).isEnabled == false, "Boolean edits merged.");
        await session.ExecuteAsync("editor/undo");
        Require((await FirstAsync()).isEnabled == true, "Boolean Undo lost the initial value.");
        Property reference = await ReadAsync(m_component, "reference");
        await session.BatchAsync("Assign reference", [reference.Assign(m_component, SceneToken())]);
        await SelectAsync(m_component);
        await RequireReferenceAsync(true);
        await session.ExecuteAsync("editor/undo");
        await RequireReferenceAsync(false);
        await session.ExecuteAsync("editor/redo");
        await RequireReferenceAsync(true);
        await session.BatchAsync("Clear reference", [reference.Assign(m_component, null)]);
        await RequireReferenceAsync(false);
        await session.ExecuteAsync("editor/undo");
        await RequireReferenceAsync(true);

        // Only detached components publish property commands with a worker generation and a document revision.
        AuthoringCommand[] commands = await session.QueryAsync<AuthoringCommand[]>("authoring/commands", m_component);
        AuthoringCommand command = commands.Single(item => item.id == "property/number");
        var invocation = new { command.id, command.generation, command.revision, input = "8" };
        await session.ExecuteAsync("authoring/invoke", invocation, m_component);
        await RequireNumberAsync(8);
        await session.RejectAsync(new Command("authoring/invoke", invocation with { input = "99" }, m_component), "Conflict");
        await RequireNumberAsync(8);
        await RequireReferenceAsync(true);
        await session.ExecuteAsync("editor/undo");
        await RequireNumberAsync(7);
        await RequireReferenceAsync(true);
    }

    private async Task CheckTransformsAsync()
    {
        await SelectAsync(m_document.first, m_document.second);
        Target first = await TransformAsync(m_document.first);
        Target second = await TransformAsync(m_document.second);
        Property position = await ReadAsync(first, "localPosition");
        await session.BatchAsync("Move X", [position.Assign(first, new Vector(11, 2, 3), "x", second)]);
        Require(
            await PositionAsync(first) == new Vector(11, 2, 3) && await PositionAsync(second) == new Vector(11, 5, 6),
            "The common X edit failed or overwrote a mixed axis."
        );
        await session.ExecuteAsync("editor/undo");
        Require(
            await PositionAsync(first) == new Vector(0, 2, 3) && await PositionAsync(second) == new Vector(0, 5, 6),
            "Multi-selection Undo lost an axis."
        );
    }

    private async Task CheckOrderAsync()
    {
        await SelectAsync(m_document.first);
        await session.ExecuteAsync("scene/set-component-index", 1, m_duplicate);
        SceneItem[] moved = await ComponentsAsync(m_document.first);
        Require(moved[1].reference == m_duplicate, "Ordering selected the wrong duplicate.");
        await session.ExecuteAsync("editor/undo");
        await CheckComponentsAsync();
        await session.ExecuteAsync("inspector/remove-component", null, m_duplicate);
        SceneItem[] remaining = await ComponentsAsync(m_document.first);
        Require(remaining.All(item => item.reference.persistentID != m_duplicate.persistentID), "The removed component remained attached.");
        await session.ExecuteAsync("editor/undo");
        await CheckComponentsAsync();
    }

    private async Task CheckRecoveryAsync()
    {
        await session.BatchAsync("Delete both objects", [
            new Command("scene/delete-game-object", null, m_document.first, m_document.second)
        ]);
        SceneItem[] objects = await session.QueryAsync<SceneItem[]>("scene/objects", m_document.scene);
        Require(objects.Length == 0, "Batch deletion was incomplete.");
        await session.ExecuteAsync("editor/undo");
        await m_document.RebindAsync(m_document.scene);
        await CheckComponentsAsync();
        await RequireReferenceAsync(true);
        Property number = await ReadAsync(m_component, "number");
        await session.BatchAsync("Rejected mutation", [
            number.Assign(m_component, 99),
            new Command("scene/set-component-index", -1, m_duplicate)
        ], "Rejected");
        await RequireNumberAsync(7);
        await RequireReferenceAsync(true);
    }

    private async Task ReopenAsync()
    {
        JsonElement saved = await session.ExecuteAsync("scene/save-scene-to-directory", string.Empty, m_document.scene);
        string path = saved.GetProperty("values").GetProperty("path").GetString()!;
        await m_document.VerifySavedAsync();
        await SelectAsync(m_document.first);
        await session.ExecuteAsync("scene/unload-scene", null, m_document.scene);
        // A selection snapshot can retain an address. Prove it no longer resolves in the Editor.
        Selection selection = await session.QueryAsync<Selection>("editor/selection");
        Require(selection.references.SequenceEqual([m_document.first]), "Closing changed the retained selection identity.");
        await session.RejectAsync(new Command("scene/rename", "Stale", m_document.first), "InvalidArguments");
        SceneItem[] remaining = await session.QueryAsync<SceneItem[]>("scene/scenes");
        Require(
            remaining.All(item => item.reference.persistentID != m_document.scene.persistentID)
            && remaining.Any(item => item.name == "UI Workflow Baseline"),
            "Closing disturbed the baseline scene."
        );
        Target? asset;
        do
        {
            Asset[] assets = await session.QueryAsync<Asset[]>("scene/assets");
            asset = assets.SingleOrDefault(candidate => candidate.path == path)?.openTarget;
        }
        while (asset is null);
        await session.ExecuteAsync("scene/load-scene-asset", null, asset);
        SceneItem[] scenes = await session.QueryAsync<SceneItem[]>("scene/scenes");
        await m_document.RebindAsync(scenes.Single(item => item.name == "UI Workflow Acceptance").reference);
        SceneItem[] objects = await session.QueryAsync<SceneItem[]>("scene/objects", m_document.scene);
        Require(
            objects.Single(item => item.reference == m_document.first).name == "Workflow First"
            && objects.Single(item => item.reference == m_document.second).name == "Workflow Second",
            "Reopen lost object names."
        );
        await CheckComponentsAsync();
        await RequireNumberAsync(7);
        await RequireReferenceAsync(true);
        await SelectAsync(m_document.first);
    }

    private async Task CheckPlayAsync()
    {
        Target edit = m_document.scene;
        await session.ExecuteAsync("play-mode/enter");
        PlayState playing;
        do
        {
            playing = await PlayAsync();
        }
        while (playing.frameCount < 60 || playing.scenes.Length == 0);
        await m_document.RebindAsync(playing.scenes.Single(scene => scene.persistentID == edit.persistentID));
        await CheckComponentsAsync();
        await session.ExecuteAsync("editor/select", null, m_document.first);
        Require(await TicksAsync(m_component, waitForSample: true) > 0, "Play did not advance the project behavior.");
        await session.ExecuteAsync("play-mode/exit");
        while ((await PlayAsync()).state != 0)
        {
            // Each receipt is serviced on the Editor owner thread while the Play world retires.
        }
        SceneItem[] scenes = await session.QueryAsync<SceneItem[]>("scene/scenes");
        await m_document.RebindAsync(scenes.Single(scene => scene.reference.persistentID == edit.persistentID).reference);
        await CheckComponentsAsync();
        Require(await TicksAsync(m_component) == 0 && await TicksAsync(m_duplicate) == 0, "Play mutations leaked into Edit.");
        await session.ExecuteAsync("editor/save");
        await m_document.VerifySavedAsync();
    }

    private async Task CheckComponentsAsync()
    {
        SceneItem[] items = await ComponentsAsync(m_document.first);
        Require(
            items.Count(item => item.typeID == TYPE_ID && !item.isMissing) == 2
            && items[1].reference.persistentID == m_component.persistentID
            && items[2].reference.persistentID == m_duplicate.persistentID,
            "Component identity, type or order changed."
        );
        m_component = items[1].reference;
        m_duplicate = items[2].reference;
    }

    private async Task SelectAsync(params Target[] targets)
    {
        Selection selection = await session.QueryAsync<Selection>("editor/selection");
        var range = new { anchorIndex = 0, endpointIndex = targets.Length - 1, selectionVersion = selection.version };
        await session.ExecuteAsync("editor/select-range", range, targets);
    }

    private async Task<SceneItem> FirstAsync()
        => (await session.QueryAsync<SceneItem[]>("scene/objects", m_document.scene)).Single(item => item.reference == m_document.first);

    private Task<SceneItem[]> ComponentsAsync(Target owner) => session.QueryAsync<SceneItem[]>("scene/components", owner);

    private async Task<Target> TransformAsync(Target owner)
        => (await ComponentsAsync(owner)).Single(item => item.typeName == "Inno.Scene.Components.Transform").reference;

    private async Task<Property> ReadAsync(
        Target target,
        string name
    ) => (await session.QueryAsync<Property[]>("scene/properties", target)).Single(item => item.inspection.name == name);

    private async Task<Vector> PositionAsync(Target target)
        => JsonSerializer.Deserialize<Vector>((await ReadAsync(target, "localPosition")).json)!;

    private async Task<int> TicksAsync(
        Target target,
        bool waitForSample = false
    ) {
        Stopwatch sampling = Stopwatch.StartNew();
        Property[] properties = await session.QueryAsync<Property[]>("scene/properties", target);
        while (waitForSample && properties.Length == 0 && sampling.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25);
            properties = await session.QueryAsync<Property[]>("scene/properties", target);
        }
        Require(properties.Length > 0, "The Inspector did not receive the component sample.");
        return JsonSerializer.Deserialize<int>(properties.Single(item => item.inspection.name == "ticks").json);
    }

    private async Task RequireNumberAsync(float expected)
    {
        float value = JsonSerializer.Deserialize<float>((await ReadAsync(m_component, "number")).json);
        Require(value == expected, $"Expected WorkflowState.number {expected}, got {value}.");
    }

    private string SceneToken()
    {
        Target target = m_document.second;
        return string.Create(CultureInfo.InvariantCulture, $"scene/{target.domain}/{target.runtimeID}/{target.persistentID:D}");
    }

    private async Task RequireReferenceAsync(bool assigned)
    {
        string? token = JsonSerializer.Deserialize<string>((await ReadAsync(m_component, "reference")).json);
        Require(token == (assigned ? SceneToken() : null), $"Unexpected WorkflowState.reference '{token}'.");
    }

    private async Task<PlayState> PlayAsync()
    {
        PlayState state = await session.QueryAsync<PlayState>("play-mode/state");
        Require(state.failure is null, state.failure ?? string.Empty);
        return state;
    }

    private async Task VerifyAsync(string stage)
    {
        Panel[] panels = await session.QueryAsync<Panel[]>("editor/panels");
        foreach (string id in new[] { "scene.inspector", "scene.hierarchy", "asset.file-browser" })
        {
            Require(panels.Any(panel => panel.id == id && panel.isAvailable && panel.isOpen), $"{id} failed during {stage}.");
        }
        await PlayAsync();
        m_verified.Add(stage);
    }

    private static void Require(
        bool condition,
        string message
    ) {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    private sealed record ComponentType(
        Guid typeID,
        string name
    );

    private sealed record AuthoringCommand(
        string id,
        long generation,
        long revision
    );

    private sealed record Asset(
        string path,
        Target? openTarget
    );

    private sealed record PlayState(
        int state,
        long frameCount,
        string? failure,
        Target[] scenes
    );

    private sealed record Vector(
        float x,
        float y,
        float z
    );

    private sealed record Inspection(string name);

    private sealed record Contract(string contract);

    private sealed record Property(
        Inspection inspection,
        Contract[] contracts,
        string json
    ) {
        internal Command Assign(
            Target target,
            object? value,
            string? componentName = null,
            Target? additional = null
        ) => new(
            "scene/set-property",
            new
            {
                property = inspection.name,
                valueContract = contracts[0].contract,
                json = JsonSerializer.Serialize(value),
                componentName
            },
            additional is null ? [target] : [target, additional]
        );
    }
}
