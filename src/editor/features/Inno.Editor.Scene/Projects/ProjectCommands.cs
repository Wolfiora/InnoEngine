using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorModule("project.commands")]
internal sealed class ProjectCommands : EditorModule
{
    private EditorProjectLauncher? m_launcher;
    private IEditorSceneWorkspace m_scenes = null!;
    private EditorContext m_editor = null!;
    private CancellationTokenSource? m_lifetime;
    private Task? m_opening;
    private TaskCompletionSource<EditorActionResult>? m_completion;
    private bool m_close;
    private bool m_quitting;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_editor = context;
        m_scenes = context.modules.Get<IEditorSceneWorkspace>();
        context.services.TryGet(out m_launcher);
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        if (m_quitting)
        {
            m_quitting = false;
            if (GetBlocker() is null)
            {
                m_launcher!.Close();
            }
            return;
        }
        if (m_opening is not { IsCompleted: true } opening)
        {
            return;
        }
        EditorActionResult result;
        if (opening.Exception is { } error)
        {
            result = EditorActionResult.Failure(EditorActionStatus.Failed, error.GetBaseException().Message);
        }
        else if (opening.IsCanceled || m_lifetime!.IsCancellationRequested)
        {
            result = EditorActionResult.Failure(EditorActionStatus.Canceled, "Opening the project was canceled.");
        }
        else if (m_close && GetBlocker() is { } reason)
        {
            result = EditorActionResult.Failure(EditorActionStatus.Conflict, $"The new project opened. {reason}");
        }
        else
        {
            m_quitting = m_close;
            result = EditorActionResult.Success();
        }
        m_completion!.TrySetResult(result);
        Retire();
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_lifetime?.Cancel();
        m_completion?.TrySetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "The workspace closed."));
        Retire();
        m_quitting = false;
    }

    internal EditorActionResult Open(
        string directory,
        bool close,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (m_launcher is not { canOpen: true } || m_opening is not null || m_quitting)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The project launcher is unavailable or busy.");
        }
        if (close && GetBlocker() is { } reason)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, reason);
        }
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Specify an existing absolute project directory.");
        }
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Path.GetRelativePath(m_editor.projectDirectory, path) == ".")
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This project is already open.");
        }
        m_lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            m_opening = m_launcher.OpenAsync(path, m_lifetime.Token);
        }
        catch
        {
            Retire();
            throw;
        }
        m_close = close;
        m_completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        return EditorActionResult.Pending(m_completion.Task);
    }

    internal EditorActionResult Quit()
    {
        if (m_launcher is null || m_opening is not null || m_quitting)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The project launcher is unavailable or busy.");
        }
        if (GetBlocker() is { } reason)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, reason);
        }
        m_quitting = true;
        return EditorActionResult.Success();
    }

    private string? GetBlocker()
    {
        if (!m_scenes.canPersist)
        {
            return "Stop Play Mode before closing this project.";
        }
        return m_scenes.scenes.Any(m_scenes.IsDirty) || m_editor.documents.documents.Any(document => document.isDirty)
               ? "Save or revert open scenes and documents first."
               : null;
    }

    private void Retire()
    {
        m_lifetime?.Dispose();
        m_lifetime = null;
        m_completion = null;
        m_opening = null;
    }
}
