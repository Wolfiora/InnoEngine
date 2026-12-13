using System;
using System.Linq;
using Inno.Core.Events;
using Inno.Editor.Interactions;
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
        if (!inputs.Contains(viewportID!))
        {
            return new EditorActionResult(
                EditorActionStatus.Unavailable,
                "The target world has no input endpoint in this host."
            );
        }
        if (context.clientID == Guid.Empty)
        {
            return new EditorActionResult(EditorActionStatus.Conflict, "Virtual input requires an action client.");
        }
        if (context.argument.kind == EditorRuntimeInputKind.FocusRelease)
        {
            return inputs.ReleaseVirtualFocus(viewportID!, context.clientID)
                   ? new EditorActionResult()
                   : new EditorActionResult(
                       EditorActionStatus.Conflict,
                       "The calling action client does not own virtual focus for this target."
                   );
        }
        if (context.argument.kind == EditorRuntimeInputKind.Scroll
            && (!float.IsFinite(context.argument.x) || !float.IsFinite(context.argument.y))
        ) {
            return new EditorActionResult(EditorActionStatus.InvalidArguments, "Scroll offsets must be finite.");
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
            return CreateValidationFailure(validation, viewportID!);
        }
        if (context.argument.kind == EditorRuntimeInputKind.FocusAcquire)
        {
            return inputs.TryAcquireVirtualFocus(viewportID!, context.clientID, context.argument.outputGeneration)
                   ? new EditorActionResult()
                   : new EditorActionResult(
                       EditorActionStatus.Conflict,
                       "Another action client owns virtual focus for this target."
                   );
        }
        if (!inputs.OwnsVirtualFocus(viewportID!, context.clientID))
        {
            return new EditorActionResult(
                EditorActionStatus.Conflict,
                "Acquire virtual focus before injecting runtime input."
            );
        }
        Event evnt;
        try
        {
            evnt = context.argument.CreateEvent();
        }
        catch (ArgumentException exception)
        {
            return new EditorActionResult(EditorActionStatus.InvalidArguments, exception.Message);
        }
        return inputs.Deliver(viewportID!, context.clientID, context.argument.outputGeneration, evnt)
               ? new EditorActionResult()
               : new EditorActionResult(
                   EditorActionStatus.Conflict,
                   "The event conflicts with physical input or an unowned virtual device."
               );
    }

    private EditorActionResult? FindViewport(
        EditorActionContext<GameScene, EditorRuntimeInput> context,
        out string? viewportID
    ) {
        if (playMode.PresentedScenes().Contains(context.target))
        {
            viewportID = EditorViewportInputs.GAME_VIEW;
            return null;
        }
        return previews.FindViewport(context.target, context.clientID, out viewportID);
    }

    private EditorActionResult CreateValidationFailure(
        EditorViewportInputs.InputValidation validation,
        string viewportID
    ) => validation switch
    {
        EditorViewportInputs.InputValidation.OutputUnavailable
            => new EditorActionResult(
                EditorActionStatus.Unavailable,
                "The target output is not ready or no longer exists."
            ),
        EditorViewportInputs.InputValidation.StaleOutput
            => new EditorActionResult(
                EditorActionStatus.Conflict,
                "The target output generation is stale; query the target again and use generation "
                + $"{inputs.GetOutputGeneration(viewportID)}."
            ),
        EditorViewportInputs.InputValidation.NonFinitePointer
            => new EditorActionResult(EditorActionStatus.InvalidArguments, "Pointer coordinates must be finite."),
        EditorViewportInputs.InputValidation.PointerOutOfBounds
            => new EditorActionResult(
                EditorActionStatus.InvalidArguments,
                "Pointer coordinates must lie within the current output pixel bounds."
            ),
        _ => throw new ArgumentOutOfRangeException(nameof(validation))
    };
}
