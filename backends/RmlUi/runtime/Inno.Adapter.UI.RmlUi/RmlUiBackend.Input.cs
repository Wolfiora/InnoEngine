using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Native.UI;
using Inno.UI;

namespace Inno.Adapter.UI.RmlUi;

public sealed unsafe partial class RmlUiBackend
{
    private readonly Dictionary<ulong, InputState> m_inputStates = [];

    private void ProcessInput(
        ulong handle,
        UIInputSnapshot input
    ) {
        InputState state = m_inputStates[handle];
        foreach (InputChange change in input.snapshot.changes)
        {
            int modifiers = (int)change.modifiers;
            switch (change.kind)
            {
                case InputChangeKind.PointerMoved:
                    ProcessPointer(handle, input.MapPointer(change.position), modifiers);
                    break;
                case InputChangeKind.ButtonPressed:
                case InputChangeKind.ButtonReleased:
                    ProcessPointer(handle, input.MapPointer(change.position), modifiers);
                    bool pressed = change.kind == InputChangeKind.ButtonPressed;
                    ThrowIfFailed(
                        RmlUiNativeRuntime.ProcessMouseButton(
                            m_runtime,
                            handle,
                            (int)change.button,
                            pressed ? (byte)1 : (byte)0,
                            modifiers
                        ),
                        "process ordered UI pointer button"
                    );
                    if (pressed)
                    {
                        state.buttons.Add(change.button);
                    }
                    else
                    {
                        state.buttons.Remove(change.button);
                    }
                    break;
                case InputChangeKind.Scrolled:
                    ThrowIfFailed(
                        RmlUiNativeRuntime.ProcessMouseWheel(m_runtime, handle, change.position.x, change.position.y, modifiers),
                        "process ordered UI wheel"
                    );
                    break;
                case InputChangeKind.KeyPressed:
                case InputChangeKind.KeyReleased:
                    bool down = change.kind == InputChangeKind.KeyPressed;
                    ThrowIfFailed(
                        RmlUiNativeRuntime.ProcessKey(m_runtime, handle, (int)change.key, down ? (byte)1 : (byte)0, modifiers),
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
                        ThrowIfFailed(RmlUiNativeRuntime.ProcessText(m_runtime, handle, text.pointer), "process ordered UI text commit");
                    }
                    break;
                case InputChangeKind.FocusLost:
                    // Move outside the document before releasing capture, so focus loss cannot click a button.
                    ProcessPointer(handle, new Vector2(-1f, -1f), 0);
                    foreach (MouseButton button in state.buttons)
                    {
                        ThrowIfFailed(
                            RmlUiNativeRuntime.ProcessMouseButton(m_runtime, handle, (int)button, 0, 0),
                            "cancel UI pointer capture"
                        );
                    }
                    foreach (KeyCode key in state.keys)
                    {
                        ThrowIfFailed(RmlUiNativeRuntime.ProcessKey(m_runtime, handle, (int)key, 0, 0), "release UI key on focus loss");
                    }
                    state.buttons.Clear();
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
        RmlUiNativeRuntime.ProcessMouseMove(m_runtime, handle, (int)position.x, (int)position.y, modifiers),
        "process UI pointer position"
    );

    private sealed class InputState
    {
        internal HashSet<KeyCode> keys { get; } = [];
        internal HashSet<MouseButton> buttons { get; } = [];
    }
}
