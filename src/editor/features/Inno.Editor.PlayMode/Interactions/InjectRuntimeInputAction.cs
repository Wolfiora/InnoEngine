using System;
using System.Linq;
using Inno.Core.Events;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_INPUT,
    description = "Injects a virtual key, pointer, text or gamepad event into the target preview or Play scene; "
                  + "the world reads it at its next frame, so step or resume afterwards."
)]
internal sealed class InjectRuntimeInputAction(
    EditorViewportInputs inputs,
    EditorPreviewModule previews,
    EditorPlayModeModule playMode
) : EditorAction<GameScene, EditorRuntimeInput>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorRuntimeInput> context)
    {
        if (FindViewport(context, out string? viewportID) is EditorActionResult refusal)
        {
            return refusal;
        }
        Event evnt;
        try
        {
            evnt = CreateEvent(context.argument);
        }
        catch (ArgumentException exception)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, exception.Message);
        }
        return inputs.Deliver(viewportID!, evnt)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The target world has no input endpoint in this host.");
    }

    internal static Event CreateEvent(EditorRuntimeInput input)
        => input.kind switch
    {
        EditorRuntimeInputKind.KeyDown => new KeyPressedEvent(0, input.key),
        EditorRuntimeInputKind.KeyUp => new KeyReleasedEvent(0, input.key),
        EditorRuntimeInputKind.PointerMove => new MouseMovedEvent(0, input.x, input.y),
        EditorRuntimeInputKind.PointerDown => new MouseButtonPressedEvent(0, input.button),
        EditorRuntimeInputKind.PointerUp => new MouseButtonReleasedEvent(0, input.button),
        EditorRuntimeInputKind.Scroll => new MouseScrolledEvent(0, input.x, input.y),
        EditorRuntimeInputKind.Text => new TextInputEvent(0, input.text),
        EditorRuntimeInputKind.GamepadConnect => new GamepadEvent(input.gamepad, GamepadEventKind.Connected),
        EditorRuntimeInputKind.GamepadValue
            => new GamepadEvent(input.gamepad, GamepadEventKind.ValueChanged, input.control, input.value),
        EditorRuntimeInputKind.GamepadDisconnect => new GamepadEvent(input.gamepad, GamepadEventKind.Disconnected),
        _ => throw new ArgumentException($"Unknown runtime input kind '{input.kind}'.", nameof(input))
    };

    private EditorActionResult? FindViewport(
        EditorActionContext<GameScene, EditorRuntimeInput> context,
        out string? viewportID
    ) {
        RuntimeSession? play = playMode.session;
        if (play is not null && play.scenes.loadedScenes.Contains(context.target))
        {
            viewportID = EditorViewportInputs.C_GAME_VIEW;
            return null;
        }
        return previews.FindViewport(context.target, context.clientID, out viewportID);
    }
}
