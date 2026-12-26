using System;
using System.Collections.Generic;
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
    private Window? m_frameWindow;
    private Task? m_opportunity;

    /// <summary>
    /// Awaits the shell deadline on the desktop dispatcher, yielding to input even when overdue.
    /// </summary>
    /// <param name="delay">
    /// Remaining frame budget, or null to follow compositor opportunities without a software limit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the wait when the application closes.
    /// </param>
    /// <returns>
    /// A presentation opportunity or a bounded wake-up for an occluded window and CLI work.
    /// </returns>
    public async ValueTask WaitForFrameAsync(
        TimeSpan? delay,
        CancellationToken cancellationToken
    ) {
        if (delay is { } remaining)
        {
            await Task.Delay(Math.Max(1, (int)Math.Ceiling(remaining.TotalMilliseconds)), cancellationToken);
            return;
        }
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { Windows.Count: > 0 } desktop
            || desktop.Windows[0] is not { IsVisible: true, WindowState: not WindowState.Minimized } window
        ) {
            await Task.Delay(16, cancellationToken);
            return;
        }

        // A compositor can stop issuing callbacks while a window is occluded. Keep only one outstanding request.
        if (m_frameWindow != window || m_opportunity is null || m_opportunity.IsCompleted)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.RequestAnimationFrame(_ => ready.TrySetResult());
            m_frameWindow = window;
            m_opportunity = ready.Task;
        }
        try
        {
            await m_opportunity.WaitAsync(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
        catch (TimeoutException) when (!cancellationToken.IsCancellationRequested)
        {
            // Pump pending close, reload and automation requests even without a submitted frame.
        }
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
