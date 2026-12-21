using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.RUN_UNTIL,
    description = "Pauses the target's preview or Play world and steps fixed-delta frames until a property of the target "
                  + "satisfies the comparison, the frame limit is reached or the timeout elapses; the world stays paused."
)]
internal sealed class RunUntilAction(
    EditorPreviewModule previews,
    EditorPlayModeModule playMode,
    SceneQueries queries
) : EditorAction<object, EditorRunUntil>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<object, EditorRunUntil> context)
    {
        EditorRunUntil request = context.argument;
        if (string.IsNullOrWhiteSpace(request.property)
            || request.maxFrames is < 1 or > EditorFrameStep.MAX_FRAMES
            || !float.IsFinite(request.timeoutSeconds)
            || request.timeoutSeconds <= 0f
            || !TryParse(request.value, out JsonNode? expected)
        ) {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                "Run-until requires a property, JSON value, 1.."
                + EditorFrameStep.MAX_FRAMES
                + " frames and a positive timeout."
            );
        }
        Inno.Scripting.Reload.ScriptExecutionSession? execution = playMode.world;
        ScriptExecutionIdentity? generation = execution?.active;
        GameScene? scene = null;
        bool play;
        EditorObjectReference subject;
        if (context.target is EditorObjectReference projected
            && generation.HasValue && queries.IsCurrentPlayReference(projected) && queries.FindHierarchyTarget(projected) is not null
        ) {
            subject = projected;
            play = true;
        }
        else if (context.target is EngineObject local)
        {
            subject = EditorObjectReference.Capture(local);
            play = false;
            scene = OwnerScene(local, previews.OwnedScenes(context.clientID));
        }
        else
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The exact target has retired.");
        }
        if (scene is null && !play)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.TargetUnavailable,
                "The target does not belong to a preview or Play world."
            );
        }
        if (play && !playMode.isPaused && !playMode.Pause())
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Play Mode is " + playMode.state + ".");
        }
        if (!play)
        {
            EditorActionResult paused = previews.Control(context, scene!, EditorPreviewActionIDs.PAUSE);
            if (!paused.succeeded) return paused;
        }
        string[] path = request.property.Split('.');
        Stopwatch clock = Stopwatch.StartNew();
        int frames = 0;
        Guid client = context.clientID;
        long initial = play ? playMode.frameCount : previews.GetPosition(scene!).frame;
        Guid id = play ? generation!.Value.sessionID : previews.GetPosition(scene!).id;
        Task<ScriptExecutionInspection?>? inspection = null;
        Task<string?>? read = null;
        bool submitting = false;
        return playMode.Schedule(id, client, Advance, context.cancellationToken);

        EditorActionResult? Advance()
        {
            if (clock.Elapsed.TotalSeconds >= request.timeoutSeconds)
            {
                return EditorActionResult.Failure(EditorActionStatus.Canceled, $"Run-until timed out after {frames} frames.");
            }
            if (play && (playMode.world?.active != generation || !playMode.isPaused)
                || !play && (scene!.isDestroyed || previews.GetPosition(scene).id != id)
            ) {
                return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The paused world changed.");
            }
            long frame = play ? playMode.frameCount : previews.GetPosition(scene!).frame;
            if (frame < initial + frames) return null;
            if (frame != initial + frames)
            {
                return EditorActionResult.Failure(EditorActionStatus.Conflict, "Another operation advanced the world.");
            }
            if (submitting) return Submit();
            string? propertyJson;
            string? unavailable = null;
            if (play && execution is not null && generation is { } identity)
            {
                inspection ??= execution.TryReadSceneInspection(
                    identity,
                    new ScriptExecutionSceneTarget(subject.persistentID, subject.runtimeIdentity.runtimeID)
                );
                if (inspection is not { IsCompleted: true }) return null;
                ScriptExecutionInspection? snapshot = inspection.GetAwaiter().GetResult();
                inspection = null;
                if (snapshot is null)
                {
                    return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The exact Play target has retired.");
                }
                propertyJson = snapshot.properties.FirstOrDefault(property => property.name == path[0])?.json;
            }
            else if (!play && previews.GetExecution(scene!) is { } preview)
            {
                read ??= preview.ReadPropertyAsync(subject.persistentID, path[0]).AsTask();
                if (!read.IsCompleted) return null;
                propertyJson = read.GetAwaiter().GetResult();
                read = null;
            }
            else
            {
                ScenePropertySnapshot? property = FindProperty(subject, path[0]);
                propertyJson = property?.json;
                unavailable = property?.unavailableReason;
            }
            if (propertyJson is null)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.InvalidArguments,
                    unavailable ?? $"The target has no readable property '{path[0]}'."
                );
            }
            JsonNode? actual = JsonNode.Parse(propertyJson);
            for (int member = 1; member < path.Length; member++)
            {
                if (actual is not JsonObject value || !value.TryGetPropertyValue(path[member], out actual))
                {
                    return EditorActionResult.Failure(
                        EditorActionStatus.InvalidArguments,
                        $"Property '{path[0]}' value {propertyJson} has no member path '{request.property}'."
                    );
                }
            }
            string json = actual?.ToJsonString() ?? "null";
            bool? met = Compare(actual, expected, request.comparison);
            if (met is null)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.InvalidArguments,
                    $"Property '{request.property}' value {json} cannot be compared numerically with {request.value}."
                );
            }
            if (met.Value)
            {
                return EditorActionResult.SuccessWithValues(
                    new Dictionary<string, string>
                    {
                        ["frames"] = frames.ToString(CultureInfo.InvariantCulture),
                        ["frame"] = frame.ToString(CultureInfo.InvariantCulture),
                        ["value"] = json
                    },
                    subject
                );
            }
            if (frames == request.maxFrames)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.Failed,
                    $"Property '{request.property}' was {json} after {frames} frames without satisfying {request.comparison} {request.value}."
                );
            }
            submitting = true;
            return Submit();
        }

        EditorActionResult? Submit()
        {
            if (play)
            {
                if (!playMode.TrySubmitStep()) return null;
            }
            else
            {
                EditorActionResult step = previews.Step(scene!, client, 1);
                if (!step.succeeded) return step;
            }
            submitting = false;
            frames++;
            return null;
        }
    }

    private ScenePropertySnapshot? FindProperty(
        EditorObjectReference subject,
        string name
    ) {
        const int PAGE = 1000;
        for (int offset = 0; ; offset += PAGE)
        {
            IReadOnlyList<ScenePropertySnapshot> page = queries.GetProperties(subject, offset, PAGE);
            ScenePropertySnapshot? property = page.FirstOrDefault(candidate => candidate.inspection.name == name);
            if (property is not null || page.Count < PAGE)
            {
                return property;
            }
        }
    }

    private static GameScene? OwnerScene(
        EngineObject target,
        IEnumerable<GameScene> worlds
    ) => target switch
    {
        GameScene scene => worlds.Contains(scene) ? scene : null,
        GameObject value => worlds.Contains(value.scene) ? value.scene : null,
        GameBehavior component => worlds.Contains(component.gameObject.scene) ? component.gameObject.scene : null,
        GameSystem system => worlds.FirstOrDefault(scene => scene.GetSystems().Contains(system)),
        _ => null
    };

    private static bool TryParse(
        string json,
        out JsonNode? node
    ) {
        try
        {
            node = JsonNode.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            node = null;
            return false;
        }
    }

    private static bool? Compare(
        JsonNode? actual,
        JsonNode? expected,
        EditorRunUntilComparison comparison
    ) {
        if (comparison is EditorRunUntilComparison.Equal or EditorRunUntilComparison.NotEqual)
        {
            return JsonNode.DeepEquals(actual, expected) == (comparison == EditorRunUntilComparison.Equal);
        }
        if (actual is not JsonValue left
            || expected is not JsonValue right
            || !left.TryGetValue(out double a)
            || !right.TryGetValue(out double b)
        ) {
            return null;
        }
        return comparison switch
        {
            EditorRunUntilComparison.Greater => a > b,
            EditorRunUntilComparison.GreaterOrEqual => a >= b,
            EditorRunUntilComparison.Less => a < b,
            _ => a <= b
        };
    }
}
