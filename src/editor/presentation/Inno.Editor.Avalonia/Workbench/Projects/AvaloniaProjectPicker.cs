using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaProjectPicker(
    AvaloniaPlatformWindow owner,
    bool enabled
) {
    private Task<(string? path, string? error)>? m_selection;
    private bool m_newWindow;

    internal bool canPick
        => enabled && m_selection is null && !owner.isClosed && owner.window.StorageProvider.CanPickFolder;

    internal EditorActionAvailability availability
        => canPick
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The project picker is unavailable or already open.");

    internal void Pick(bool newWindow)
    {
        m_newWindow = newWindow;
        m_selection = PickAsync(owner.window);
    }

    internal string? Advance(
        IEditorInteractionHost interactions,
        Action<EditorActionRequest> submit
    ) {
        if (m_selection is not { IsCompleted: true } selection)
        {
            return null;
        }
        m_selection = null;
        (string? path, string? error) = selection.GetAwaiter().GetResult();
        if (path is not null)
        {
            submit(interactions.CreateRequest(m_newWindow ? "project/open-window" : "project/open", path));
        }
        return error;
    }

    internal void Retire() => m_selection = null;

    private static async Task<(string? path, string? error)> PickAsync(Window window)
    {
        try
        {
            string? path = await AvaloniaEditorDesktop.PickProjectDirectoryAsync(window).ConfigureAwait(false);
            return path is null ? (null, null) : (Path.GetFullPath(path), null);
        }
        catch (Exception exception)
        {
            return (null, $"Could not select a project folder. {exception.Message}");
        }
    }
}
