using System;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal abstract class AvaloniaWindowExtension : EditorModal
{
    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context) {}

    internal abstract WindowSession? Open(EditorWorkbench workbench);

    internal sealed record WindowSession(
        Window window,
        Func<bool> advance,
        Action closed,
        Action retire,
        Action? fail = null,
        Action<bool>? assetDragChanged = null
    );
}
