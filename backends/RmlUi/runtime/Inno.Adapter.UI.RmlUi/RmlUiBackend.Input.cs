using System;
using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Native.UI;
using Inno.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    private void ProcessInput(
        UIContextHandle context,
        UIInputSnapshot input,
        Action<int>? consume
    ) {
        ulong handle = Require(context);
        if (!m_inputStates.TryGetValue(handle, out InputState? state))
        {
            throw new InvalidOperationException("The UI context has been retired.");
        }
        Vector2 pointer = input.mousePosition;
        for (int index = 0; index < input.snapshot.changes.Count; index++)
        {
            InputChange change = input.snapshot.changes[index];
            int modifiers = (int)change.modifiers;

            void Deliver(
                Result result,
                string operation,
                bool pointerEvent = false
            ) {
                bool capturedRelease = change.kind == InputChangeKind.ButtonReleased && state.captured.Contains(change.button);
                if (result == Result.Consumed || result == Result.Success && capturedRelease)
                {
                    // A document body covers the canvas but does not claim a gameplay click.
                    if (consume is not null
                        && (!pointerEvent || HasElementAtPoint(context, pointer) || state.captured.Contains(change.button))
                    ) {
                        consume(index);
                        if (change.kind == InputChangeKind.ButtonPressed) state.captured.Add(change.button);
                    }
                    return;
                }
                ThrowIfFailed(result, operation);
            }

            switch (change.kind)
            {
                case InputChangeKind.PointerMoved:
                    pointer = input.MapPointer(change.position);
                    ProcessPointer(handle, pointer, modifiers);
                    break;
                case InputChangeKind.ButtonPressed:
                case InputChangeKind.ButtonReleased:
                    pointer = input.MapPointer(change.position);
                    ProcessPointer(handle, pointer, modifiers);
                    bool pressed = change.kind == InputChangeKind.ButtonPressed;
                    Deliver(
                        InvokeProcessMouseButton(handle, (int)change.button, pressed ? (byte)1 : (byte)0, modifiers),
                        "process ordered UI pointer button",
                        pointerEvent: true
                    );
                    if (pressed)
                    {
                        state.buttons.Add(change.button);
                    }
                    else
                    {
                        state.captured.Remove(change.button);
                        state.buttons.Remove(change.button);
                    }
                    break;
                case InputChangeKind.Scrolled:
                    Deliver(
                        InvokeProcessMouseWheel(handle, change.position.x, change.position.y, modifiers),
                        "process ordered UI wheel",
                        pointerEvent: true
                    );
                    break;
                case InputChangeKind.KeyPressed:
                case InputChangeKind.KeyReleased:
                    bool down = change.kind == InputChangeKind.KeyPressed;
                    Deliver(
                        InvokeProcessKey(handle, (int)change.key, down ? (byte)1 : (byte)0, modifiers),
                        "process ordered UI key"
                    );
                    if (down)
                    {
                        state.keys.Add(change.key);
                    }
                    else
                    {
                        state.keys.Remove(change.key);
                    }
                    break;
                case InputChangeKind.TextCommitted:
                    using (var text = new RmlUiUtf8String(change.text ?? string.Empty))
                    {
                        Deliver(InvokeProcessText(handle, text.pointer), "process ordered UI text commit");
                    }
                    break;
                case InputChangeKind.FocusLost:
                    // Move outside the document before releasing capture, so focus loss cannot click a button.
                    ProcessPointer(handle, new Vector2(-1f, -1f), 0);
                    foreach (MouseButton button in state.buttons)
                    {
                        Result result = InvokeProcessMouseButton(handle, (int)button, 0, 0);
                        if (result != Result.Consumed) ThrowIfFailed(result, "cancel UI pointer capture");
                    }
                    foreach (KeyCode key in state.keys)
                    {
                        Result result = InvokeProcessKey(handle, (int)key, 0, 0);
                        if (result != Result.Consumed) ThrowIfFailed(result, "release UI key on focus loss");
                    }
                    state.buttons.Clear();
                    state.captured.Clear();
                    state.keys.Clear();
                    break;
            }
        }
        // A resized surface may change the mapping even when the physical pointer did not move.
        ProcessPointer(handle, input.mousePosition, (int)input.snapshot.modifiers);
    }

    private void ProcessPointer(
        ulong handle,
        Vector2 position,
        int modifiers
    ) => ThrowIfFailed(
        InvokeProcessMouseMove(handle, (int)position.x, (int)position.y, modifiers),
        "process UI pointer position"
    );

    private sealed class InputState
    {
        internal HashSet<KeyCode> keys { get; } = [];
        internal HashSet<MouseButton> captured { get; } = [];
        internal HashSet<MouseButton> buttons { get; } = [];
    }
}
