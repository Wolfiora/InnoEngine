using System;
using System.Collections.Generic;
using System.Diagnostics;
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
public sealed class AvaloniaEditorDesktop
{
    private long m_frameDeadline;

    /// <summary>
    /// Schedules the next desktop frame on a 60 Hz clock. Call serially from the desktop dispatcher.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels the wait when the application closes.
    /// </param>
    /// <returns>
    /// A wait that yields to native input even when the previous frame exceeded its budget.
    /// </returns>
    public ValueTask WaitForFrameAsync(CancellationToken cancellationToken)
    {
        // Count update and rendering time toward the interval. Drop missed deadlines
        // after an overrun so the dispatcher never runs a burst of catch-up frames.
        long now = Stopwatch.GetTimestamp();
        m_frameDeadline = Math.Max(now, m_frameDeadline + Stopwatch.Frequency / 60);
        double remaining = Stopwatch.GetElapsedTime(now, m_frameDeadline).TotalMilliseconds;
        int delay = Math.Max(1, (int)Math.Ceiling(remaining));
        return new ValueTask(Task.Delay(delay, cancellationToken));
    }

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
    public static int Run(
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

    internal static async Task<string?> PickProjectDirectoryAsync(Window owner)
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

    private static async Task<int> StartProjectAsync(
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

    private static async Task<string?> PromptForProjectAsync()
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
