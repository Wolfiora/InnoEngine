using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaProjectPicker(
    AvaloniaPlatformWindow owner,
    Func<Window, Task<string?>> pickDirectory,
    Func<string, CancellationToken, Task>? switchProject
) {
    private Task<(string? path, string? error)>? m_selection;
    private Func<string?>? m_validate;
    private Task<string?>? m_opening;
    private CancellationTokenSource? m_cancellation;

    internal bool canPick
        => switchProject is not null && m_selection is null && m_opening is null
           && !owner.isClosed && owner.window.StorageProvider.CanPickFolder;

    internal void Pick(Func<string?> validate)
    {
        m_validate = validate;
        m_selection = PickAsync(owner.window);
    }

    internal string? Advance(string projectDirectory)
    {
        if (m_opening is { IsCompleted: true } opening)
        {
            string? failure = opening.GetAwaiter().GetResult() ?? m_validate!();
            Retire();
            if (failure is null)
            {
                owner.RequestClose();
            }
            return failure;
        }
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
        m_validate = validate;
        m_cancellation = new CancellationTokenSource();
        m_opening = OpenAsync(path, m_cancellation.Token);
        return null;
    }

    internal void Retire()
    {
        m_cancellation?.Cancel();
        m_cancellation?.Dispose();
        m_cancellation = null;
        m_opening = null;
        m_selection = null;
        m_validate = null;
    }

    private async Task<string?> OpenAsync(
        string directory,
        CancellationToken cancellationToken
    ) {
        try
        {
            await switchProject!(directory, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return $"Could not open project '{directory}'. {exception.Message}";
        }
    }

    private async Task<(string? path, string? error)> PickAsync(Window window)
    {
        try
        {
            string? path = await pickDirectory(window).ConfigureAwait(false);
            return path is null ? (null, null) : (Path.GetFullPath(path), null);
        }
        catch (Exception exception)
        {
            return (null, $"Could not select a project folder. {exception.Message}");
        }
    }
}
