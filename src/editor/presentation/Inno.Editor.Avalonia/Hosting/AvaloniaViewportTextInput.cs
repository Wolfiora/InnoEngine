using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaViewportTextInput : TextInputMethodClient
{
    private readonly Action<TextCompositionEvent> m_enqueue;
    private PlatformTextInputRequest? m_request;
    private bool m_composing;

    internal AvaloniaViewportTextInput(
        AvaloniaViewport viewport,
        Window host,
        Action<TextCompositionEvent> enqueue
    ) {
        this.viewport = viewport;
        this.host = host;
        m_enqueue = enqueue;
        viewport.TextInputMethodClientRequested += OnClientRequested;
        viewport.TextInput += OnTextInput;
    }

    /// <inheritdoc/>
    public override Visual TextViewVisual => host;

    /// <inheritdoc/>
    public override bool SupportsPreedit => true;

    /// <inheritdoc/>
    public override bool SupportsSurroundingText => false;

    /// <inheritdoc/>
    public override string SurroundingText => string.Empty;

    /// <inheritdoc/>
    public override Rect CursorRectangle
        => m_request?.area is TextInputArea area ? new Rect(area.x, area.y, area.width, area.height) : default;

    /// <inheritdoc/>
    public override TextSelection Selection
    {
        get => default;
        set {}
    }

    /// <summary>
    /// Updates the focused viewport's composition without a known caret position.
    /// </summary>
    /// <param name="text">
    /// Uncommitted text, or null or empty to cancel the composition.
    /// </param>
    public override void SetPreeditText(string? text) => SetPreeditText(text, null);

    /// <summary>
    /// Forwards an input method update to the window that owns the active viewport.
    /// </summary>
    /// <param name="text">
    /// Uncommitted text, or null or empty to cancel the composition.
    /// </param>
    /// <param name="cursorPos">
    /// UTF-16 caret offset in the composition. Missing or invalid offsets indicate an unknown position.
    /// </param>
    public override void SetPreeditText(
        string? text,
        int? cursorPos
    ) {
        if (m_request is null)
        {
            return;
        }
        if (string.IsNullOrEmpty(text))
        {
            CancelComposition();
            return;
        }
        if (!host.IsActive || !viewport.IsFocused)
        {
            return;
        }
        int offset = cursorPos ?? -1;
        if (offset < -1 || offset > text.Length
            || offset > 0 && offset < text.Length && char.IsSurrogatePair(text, offset - 1)
        ) {
            offset = -1;
        }
        m_composing = true;
        m_enqueue(new TextCompositionEvent(m_request.windowID, new TextComposition(text, offset)));
    }

    internal AvaloniaViewport viewport { get; }

    internal Window host { get; }

    internal bool HasOwner(PlatformTextInputRequest? request) => m_request?.owner == request?.owner;

    internal void Update(PlatformTextInputRequest? request)
    {
        if (m_request == request)
        {
            return;
        }
        bool requery = m_request?.owner != request?.owner;
        if (requery && m_request is not null)
        {
            CancelComposition();
            m_request = null;
            RequestReset();
        }
        m_request = request;
        if (requery)
        {
            viewport.RaiseEvent(new TextInputMethodClientRequeryRequestedEventArgs
            {
                RoutedEvent = InputMethod.TextInputMethodClientRequeryRequestedEvent
            });
        }
        RaiseCursorRectangleChanged();
    }

    internal void Detach()
    {
        Update(null);
        viewport.TextInputMethodClientRequested -= OnClientRequested;
        viewport.TextInput -= OnTextInput;
    }

    private void CancelComposition()
    {
        if (m_composing && m_request is not null)
        {
            m_composing = false;
            m_enqueue(new TextCompositionEvent(m_request.windowID, null));
        }
    }

    private void OnClientRequested(
        object? sender,
        TextInputMethodClientRequestedEventArgs args
    ) {
        if (m_request is not null)
        {
            args.Client = this;
        }
    }

    private void OnTextInput(
        object? sender,
        TextInputEventArgs args
    ) {
        if (!args.Handled && !string.IsNullOrEmpty(args.Text))
        {
            // The window sends the commit, which also clears the input backend's composition.
            m_composing = false;
        }
    }
}
