using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaProjectPicker(
    AvaloniaPlatformWindow owner,
    Func<string, CancellationToken, Task>? switchProject
) {
    private Task<(string? path, string? error)>? m_selection;
    private Func<string?>? m_validateClose;
    private Task<string?>? m_opening;
    private CancellationTokenSource? m_cancellation;

    internal bool canPick
        => switchProject is not null && m_selection is null && m_opening is null
           && !owner.isClosed && owner.window.StorageProvider.CanPickFolder;

    internal EditorActionAvailability availability
        => canPick
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The project picker is unavailable or already open.");

    internal void Pick(Func<string?>? validateClose)
    {
        m_validateClose = validateClose;
        m_selection = PickAsync(owner.window);
    }

    internal string? Advance(string projectDirectory)
    {
        if (m_opening is { IsCompleted: true } opening)
        {
            Func<string?>? validateClose = m_validateClose;
            string? failure = opening.GetAwaiter().GetResult() ?? validateClose?.Invoke();
            Retire();
            if (failure is null && validateClose is not null)
            {
                owner.RequestClose();
            }
            return failure;
        }
        if (m_selection is not { IsCompleted: true } selection)
        {
            return null;
        }

        Func<string?>? validate = m_validateClose;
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
        if (validate?.Invoke() is { } rejection)
        {
            return rejection;
        }
        m_validateClose = validate;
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
        m_validateClose = null;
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
