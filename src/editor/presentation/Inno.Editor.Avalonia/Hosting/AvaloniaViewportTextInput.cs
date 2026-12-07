using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Inno.Core.Input;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaViewportTextInput : TextInputMethodClient
{
    private PlatformTextInputRequest? m_request;

    internal AvaloniaViewportTextInput(
        AvaloniaViewport viewport,
        Window host
    ) {
        this.viewport = viewport;
        this.host = host;
        viewport.TextInputMethodClientRequested += OnClientRequested;
    }

    /// <inheritdoc/>
    public override Visual TextViewVisual => host;

    /// <inheritdoc/>
    public override bool SupportsPreedit => false;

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

    internal AvaloniaViewport viewport { get; }

    internal Window host { get; }

    internal void Update(PlatformTextInputRequest? request)
    {
        if (m_request == request)
        {
            return;
        }
        bool requery = m_request?.owner != request?.owner;
        if (requery && m_request is not null)
        {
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
}
