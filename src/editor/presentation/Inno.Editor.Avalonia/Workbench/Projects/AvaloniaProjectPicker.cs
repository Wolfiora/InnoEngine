using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaProjectPicker(
    AvaloniaPlatformWindow owner,
    Action<string>? switchProject
) {
    private Task<(string? path, string? error)>? m_selection;
    private Func<string?>? m_validate;

    internal bool canPick
        => switchProject is not null && m_selection is null
           && !owner.isClosed && owner.window.StorageProvider.CanPickFolder;

    internal void Pick(Func<string?> validate)
    {
        m_validate = validate;
        m_selection = PickAsync(owner.window);
    }

    internal string? Advance(string projectDirectory)
    {
        if (m_selection is not { IsCompleted: true } selection)
        {
            return null;
        }

        Func<string?> validate = m_validate!;
        Retire();
        (string? path, string? error) = selection.GetAwaiter().GetResult();
        if (path is null)
        {
            return error;
        }
        if (StringComparer.Ordinal.Equals(Path.TrimEndingDirectorySeparator(projectDirectory), Path.TrimEndingDirectorySeparator(path)))
        {
            return null;
        }
        if (validate() is { } rejection)
        {
            return rejection;
        }
        switchProject!(path);
        owner.RequestClose();
        return null;
    }

    internal void Retire()
    {
        m_selection = null;
        m_validate = null;
    }

    private static async Task<(string? path, string? error)> PickAsync(Window window)
    {
        try
        {
            string? path = await AvaloniaEditorDesktop.PickProjectDirectoryAsync(window);
            return path is null ? (null, null) : (Path.GetFullPath(path), null);
        }
        catch (Exception exception)
        {
            return (null, $"Could not select a project folder. {exception.Message}");
        }
    }
}
