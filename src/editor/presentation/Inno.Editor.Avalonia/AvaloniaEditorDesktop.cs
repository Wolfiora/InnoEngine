using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Inno.Adapter.Presentation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Hosts the Editor on the desktop application's main thread.
/// </summary>
public sealed class AvaloniaEditorDesktop
{
    /// <summary>
    /// Starts the desktop dispatcher for one project. A project switch launches an independent Editor
    /// so the single-threaded graphics device is initialized only once in this process.
    /// </summary>
    /// <param name="arguments">
    /// The initial project and command-line options. An empty array prompts for a project on startup.
    /// </param>
    /// <param name="runProject">
    /// Runs one project and returns after its resources retire.
    /// </param>
    /// <param name="showTemplateStatusIcon">
    /// Adds an Editor status icon on desktops that support template status icons.
    /// </param>
    /// <param name="cancellationToken">
    /// Requests cancellation of the Editor session.
    /// </param>
    /// <returns>
    /// The Editor session's exit code.
    /// </returns>
    public int Run(
        string[] arguments,
        Func<string[], CancellationToken, Task<int>> runProject,
        bool showTemplateStatusIcon,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(runProject);
        using CancellationTokenSource lifetimeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IClassicDesktopStyleApplicationLifetime? lifetime = null;
        ExceptionDispatchInfo? failure = null;
        bool quitRequested = false;

        int result = AppBuilder.Configure(() => new App(RunEditorAsync, showTemplateStatusIcon))
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(
                [],
                desktop =>
                {
                    lifetime = desktop;
                    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    desktop.ShutdownRequested += (
                        _,
                        args
                    ) =>
                    {
                        args.Cancel = true;
                        quitRequested = true;
                        lifetimeCancellation.Cancel();
                    };
                }
            );
        failure?.Throw();
        return result;

        async Task RunEditorAsync()
        {
            int exitCode = 0;
            try
            {
                exitCode = await StartProjectAsync(arguments, runProject, lifetimeCancellation.Token);
            }
            catch (OperationCanceledException) when (quitRequested && !cancellationToken.IsCancellationRequested)
            {
                // Desktop quit completed after the Editor released its resources.
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                exitCode = 1;
            }
            finally
            {
                lifetime!.Shutdown(exitCode);
            }
        }
    }

    /// <summary>
    /// Creates and mounts the workbench for the current Editor window.
    /// </summary>
    /// <param name="presentation">
    /// The platform-owned Avalonia presentation context.
    /// </param>
    /// <param name="createRuntime">
    /// Creates the shared Editor interaction runtime with the presentation's services.
    /// </param>
    /// <param name="switchProject">
    /// Opens a project independently and completes when ready. A null callback disables the project picker.
    /// </param>
    /// <returns>
    /// The presentation runtime owned by the Editor session.
    /// </returns>
    public AvaloniaEditorRuntime CreateRuntime(
        IPresentationContext presentation,
        Func<IEnumerable<object>, EditorInteractionRuntime> createRuntime,
        Func<string, CancellationToken, Task>? switchProject = null
    ) {
        ArgumentNullException.ThrowIfNull(createRuntime);
        if (presentation is not AvaloniaPresentationContext context)
        {
            throw new ArgumentException("The workbench requires an Avalonia desktop presentation.", nameof(presentation));
        }
        var projects = new AvaloniaProjectPicker(context.window, PickProjectDirectoryAsync, switchProject);
        EditorWorkbench? mounted = null;
        EditorInteractionRuntime? runtime = null;
        Func<EditorWorkbench> workbench = () => (
            mounted
            ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        );
        var previews = new AvaloniaPreviewControls(context, () => (
            runtime?.interactions ?? throw new InvalidOperationException("The Avalonia workbench is not constructed.")
        ));
        runtime = createRuntime([projects, workbench, previews, context.theme]);
        try
        {
            var editor = new AvaloniaEditorRuntime(runtime, context, projects);
            mounted = editor.workbench;
            context.Mount(mounted);
            return editor;
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    private async Task<string?> PickProjectDirectoryAsync(Window owner)
    {
        IReadOnlyList<IStorageFolder> folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Inno Project",
            AllowMultiple = false
        });
        if (folders.Count != 1)
        {
            return null;
        }
        using IStorageFolder folder = folders[0];
        return folder.TryGetLocalPath() ?? throw new InvalidOperationException("The Editor requires a local project directory.");
    }

    private async Task<int> StartProjectAsync(
        string[] arguments,
        Func<string[], CancellationToken, Task<int>> runProject,
        CancellationToken cancellationToken
    ) {
        if (arguments.Length == 0)
        {
            string? selected = await PromptForProjectAsync();
            if (selected is null)
            {
                return 0;
            }
            arguments = [selected];
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await runProject(arguments, cancellationToken);
    }

    private async Task<string?> PromptForProjectAsync()
    {
        var owner = new Window
        {
            Title = "InnoEngine Editor",
            Width = 480,
            Height = 240,
            CanResize = false
        };
        owner.Show();
        try
        {
            return await PickProjectDirectoryAsync(owner);
        }
        finally
        {
            owner.Close();
        }
    }
}
