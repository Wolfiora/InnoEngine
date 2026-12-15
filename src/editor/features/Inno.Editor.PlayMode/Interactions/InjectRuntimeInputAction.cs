using System;
using Inno.Core.Events;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.INPUT,
    description = "Acquires or releases client-scoped virtual focus, or injects a "
                  + "virtual key, pointer, text or gamepad event into the target preview or Play scene; "
                  + "the world reads input at its next frame, so step or resume afterwards."
)]
internal sealed class InjectRuntimeInputAction(
    EditorViewportInputs inputs,
    EditorPreviewModule previews,
    SceneQueries queries
) : EditorAction<object, EditorRuntimeInput>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<object, EditorRuntimeInput> context)
    {
        if (FindViewport(context, out string? viewportID) is EditorActionResult refusal)
        {
            return refusal;
        }
        if (!inputs.Contains(viewportID!))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "The target world has no input endpoint in this host."
            );
        }
        if (context.clientID == Guid.Empty)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Virtual input requires an action client.");
        }
        if (context.argument.kind == EditorRuntimeInputKind.FocusRelease)
        {
            return inputs.ReleaseVirtualFocus(viewportID!, context.clientID)
                   ? EditorActionResult.Success()
                   : EditorActionResult.Failure(
                       EditorActionStatus.Conflict,
                       "The calling action client does not own virtual focus for this target."
                   );
        }
        if (context.argument.kind == EditorRuntimeInputKind.Scroll
            && (!float.IsFinite(context.argument.x) || !float.IsFinite(context.argument.y))
        ) {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Scroll offsets must be finite.");
        }
        EditorViewportInputs.InputValidation validation = context.argument.kind == EditorRuntimeInputKind.PointerMove
                                                          ? inputs.ValidateVirtualPointer(
                                                              viewportID!,
                                                              context.argument.outputGeneration,
                                                              context.argument.x,
                                                              context.argument.y
                                                          )
                                                          : inputs.ValidateVirtualInput(viewportID!, context.argument.outputGeneration);
        if (validation != EditorViewportInputs.InputValidation.Valid)
        {
            return ValidationFailure(validation, inputs.GetOutputGeneration(viewportID!));
        }
        if (context.argument.kind == EditorRuntimeInputKind.FocusAcquire)
        {
            return inputs.TryAcquireVirtualFocus(viewportID!, context.clientID, context.argument.outputGeneration)
                   ? EditorActionResult.Success()
                   : EditorActionResult.Failure(
                       EditorActionStatus.Conflict,
                       "Another action client owns virtual focus for this target."
                   );
        }
        if (!inputs.OwnsVirtualFocus(viewportID!, context.clientID))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Conflict,
                "Acquire virtual focus before injecting runtime input."
            );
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
        return inputs.Deliver(viewportID!, context.clientID, context.argument.outputGeneration, evnt)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(
                   EditorActionStatus.Conflict,
                   "The event conflicts with physical input or an unowned virtual device."
               );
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
        EditorActionContext<object, EditorRuntimeInput> context,
        out string? viewportID
    ) {
        if (context.target is EditorObjectReference reference
            && queries.IsCurrentPlayReference(reference)
            && queries.FindHierarchyTarget(reference) is { kind: SceneObjectKind.Scene }
        ) {
            viewportID = EditorViewportInputs.GAME_VIEW;
            return null;
        }
        if (context.target is GameScene preview)
        {
            return previews.FindViewport(preview, context.clientID, out viewportID);
        }
        viewportID = null;
        return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The target is not an input-enabled scene.");
    }

    private static EditorActionResult ValidationFailure(
        EditorViewportInputs.InputValidation validation,
        ulong currentGeneration
    ) => validation switch
    {
        EditorViewportInputs.InputValidation.OutputUnavailable
            => EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "The target output is not ready or no longer exists."
            ),
        EditorViewportInputs.InputValidation.StaleOutput
            => EditorActionResult.Failure(
                EditorActionStatus.Conflict,
                $"The target output generation is stale; query the target again and use generation {currentGeneration}."
            ),
        EditorViewportInputs.InputValidation.NonFinitePointer
            => EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Pointer coordinates must be finite."),
        EditorViewportInputs.InputValidation.PointerOutOfBounds
            => EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                "Pointer coordinates must lie within the current output pixel bounds."
            ),
        _ => throw new ArgumentOutOfRangeException(nameof(validation))
    };
}
