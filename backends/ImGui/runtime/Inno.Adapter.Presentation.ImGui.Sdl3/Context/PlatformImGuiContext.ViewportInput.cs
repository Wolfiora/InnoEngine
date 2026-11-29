using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Native.ImGui;

using ImGuiNative = Inno.Native.ImGui.ImGui;

namespace Inno.Adapter.Presentation.ImGui;

public sealed unsafe partial class PlatformImGuiContext
{
    /// <summary>
    /// Draws one independently focusable runtime image during the current owner-thread frame.
    /// </summary>
    /// <param name="id">
    /// Unique rendering identity, drawn once per frame.
    /// </param>
    /// <param name="texture">
    /// Borrowed registered texture.
    /// </param>
    /// <param name="size">
    /// Positive finite logical image size.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// There is no active frame or the identity was already drawn.
    /// </exception>
    public void DrawViewport(
        string id,
        ImGuiTextureHandle texture,
        Vector2 size
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!m_isFrameActive)
        {
            throw new InvalidOperationException("A viewport can only be drawn inside a presentation frame.");
        }
        if (m_viewportInputs.ContainsKey(id))
        {
            throw new InvalidOperationException("A runtime viewport can only be drawn once per frame.");
        }
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0f || size.Y <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }
        ImGuiNative.Raw.SetCurrentContext(m_context);
        Vector2 origin = ImGuiNative.GetCursorScreenPos();
        DrawImage(texture, size);
        ImGuiNative.SetCursorScreenPos(origin);
        _ = ImGuiNative.InvisibleButton(id, size, (int)(ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.EnableNav));
        ImGuiViewport* viewport = ImGuiNative.Raw.GetWindowViewport();
        ImGuiWindow* window = ImGuiNative.Raw.GetCurrentWindow();
        m_viewportInputs.Add(
            id,
            new ViewportInputItem(
                ImGuiNative.GetItemID(),
                window->ID,
                viewport->ID,
                origin - new Vector2(viewport->Pos.X, viewport->Pos.Y),
                origin,
                size
            )
        );
    }

    /// <summary>
    /// Copies final image focus after every control and popup in the frame has been evaluated.
    /// </summary>
    /// <returns>
    /// Immutable backend-neutral data that remains readable after the next frame or context disposal.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Drawing is still in progress.
    /// </exception>
    public IReadOnlyList<PresentationViewportInput> CaptureViewportInput()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_isFrameActive)
        {
            throw new InvalidOperationException("Viewport input is captured after presentation completes.");
        }
        var result = new List<PresentationViewportInput>(m_viewportInputs.Count);
        foreach ((string id, ViewportInputItem item) in m_viewportInputs)
        {
            bool unblocked = m_context->OpenPopupStack.Size == 0 && (m_context->ActiveId == 0 || m_context->ActiveId == item.itemID);
            bool focused = unblocked && m_context->NavId == item.itemID
                           && m_context->NavWindow is not null && m_context->NavWindow->ID == item.windowID;
            var mouse = new Vector2(m_context->IO.MousePos.X, m_context->IO.MousePos.Y);
            Vector2 local = mouse - item.screenOrigin;
            bool hovered = unblocked && m_context->HoveredWindow is not null && m_context->HoveredWindow->ID == item.windowID
                           && local.X >= 0f && local.Y >= 0f && local.X < item.size.X && local.Y < item.size.Y;
            result.Add(new PresentationViewportInput(id, item.viewportID, item.origin, item.size, focused, hovered));
        }
        return result.AsReadOnly();
    }

    private sealed record ViewportInputItem(
        uint itemID,
        uint windowID,
        uint viewportID,
        Vector2 origin,
        Vector2 screenOrigin,
        Vector2 size
    );
}
