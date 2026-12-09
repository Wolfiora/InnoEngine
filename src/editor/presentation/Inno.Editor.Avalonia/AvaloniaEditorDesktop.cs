using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Hosts the Editor on the desktop application's main thread.
/// </summary>
public static class AvaloniaEditorDesktop
{
    /// <summary>
    /// Starts the desktop dispatcher and runs one Editor project at a time.
    /// </summary>
    /// <param name="arguments">
    /// The initial project and command-line options. An empty array prompts for a project on startup.
    /// </param>
    /// <param name="runProject">
    /// Runs one project and returns after its resources retire. The supplied callback records the next project
    /// before the active project requests its normal close.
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
    public static int Run(
        string[] arguments,
        Func<string[], Action<string>, CancellationToken, Task<int>> runProject,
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
                exitCode = await RunProjectsAsync(arguments, runProject, lifetimeCancellation.Token);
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

    internal static async Task<string?> PickProjectDirectoryAsync(
        Window owner,
        string title = "Open Inno Project"
    ) {
        IReadOnlyList<IStorageFolder> folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        if (folders.Count != 1)
        {
            return null;
        }
        using IStorageFolder folder = folders[0];
        return folder.TryGetLocalPath();
    }

    private static async Task<int> RunProjectsAsync(
        string[] arguments,
        Func<string[], Action<string>, CancellationToken, Task<int>> runProject,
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

        string[] current = arguments;
        bool isSwitching = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? requested = null;
            int result;
            try
            {
                result = await runProject(current, path => requested = path, cancellationToken);
            }
            catch (Exception exception) when (isSwitching && exception is IOException or UnauthorizedAccessException or TimeoutException)
            {
                string message = $"Could not open project '{current[0]}'. {exception.Message}";
                Console.Error.WriteLine(message);
                string? selected = await PromptForProjectAsync(message);
                if (selected is null)
                {
                    return 1;
                }
                current = [selected, .. arguments.AsSpan(1)];
                continue;
            }
            if (result != 0 || requested is null)
            {
                return result;
            }
            current = [requested, .. arguments.AsSpan(1)];
            isSwitching = true;
        }
    }

    private static async Task<string?> PromptForProjectAsync(string? error = null)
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
            return await PickProjectDirectoryAsync(owner, error ?? "Open Inno Project");
        }
        finally
        {
            owner.Close();
        }
    }
}
