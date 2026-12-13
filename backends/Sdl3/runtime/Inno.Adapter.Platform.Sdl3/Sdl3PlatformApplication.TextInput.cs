using System;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Native.Sdl3;
using Inno.Platform;

namespace Inno.Adapter.Platform.Sdl3;

public sealed unsafe partial class Sdl3PlatformApplication
{
    private uint m_textInputWindowID;
    private RuntimeIdentity? m_textInputOwner;

    /// <inheritdoc/>
    public void SetTextInput(PlatformTextInputRequest? request)
    {
        ValidateOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        Sdl3PlatformWindow? target = null;
        if (request is not null)
        {
            if (!m_windows.TryGetValue(request.windowID, out target))
            {
                throw new InvalidOperationException(
                    $"Text input target window '{request.windowID}' is no longer owned by this application."
                );
            }
            if (!target.isFocused || !target.isVisible || target.isClosed) target = null;
        }
        uint targetID = target?.windowID ?? 0;
        if (m_textInputWindowID != targetID || m_textInputOwner != request?.owner) StopTextInput();
        if (target is null || request is null) return;
        var rectangle = new SDLRect()
        {
            X = checked((int)MathF.Floor(request.area.x)),
            Y = checked((int)MathF.Floor(request.area.y)),
            W = Math.Max(1, checked((int)MathF.Ceiling(request.area.width))),
            H = Math.Max(1, checked((int)MathF.Ceiling(request.area.height)))
        };
        if (m_api.Raw.SetTextInputArea(target.sdlWindow, &rectangle, 0) == 0)
        {
            throw new InvalidOperationException(windowOperations.text.ReadError() ?? "SDL text-entry caret placement failed.");
        }
        if (m_textInputWindowID == targetID) return;
        if (m_api.Raw.StartTextInput(target.sdlWindow) == 0)
        {
            throw new InvalidOperationException(windowOperations.text.ReadError() ?? "SDL text-entry activation failed.");
        }
        m_textInputWindowID = targetID;
        m_textInputOwner = request.owner;
    }

    private void StopTextInput()
    {
        if (m_textInputWindowID != 0 && m_windows.TryGetValue(m_textInputWindowID, out Sdl3PlatformWindow? previous))
        {
            if (m_api.Raw.StopTextInput(previous.sdlWindow) == 0)
            {
                throw new InvalidOperationException(windowOperations.text.ReadError() ?? "SDL text-entry cancellation failed.");
            }
        }
        if (m_composingWindows.Remove(m_textInputWindowID))
        {
            m_pendingEvents.Add(new TextCompositionEvent(m_textInputWindowID, null));
        }
        m_textInputWindowID = 0;
        m_textInputOwner = null;
    }
}
