using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Inno.Testing.Processes;

namespace Inno.Editor.Automation.Integration.Tests;

internal sealed class EditorProcess : IAsyncDisposable
{
    private readonly EditorAutomationSessions m_editorAutomationSessions = new();
    private readonly Process m_process;
    private readonly Task<string> m_output;
    private readonly Task<string> m_errors;
    private readonly EditorAutomationSession m_session;
    private Action<string, string>? m_writeFailureOutput;
    private bool m_closed;

    private EditorProcess(
        Process process,
        Task<string> output,
        Task<string> errors,
        EditorAutomationSession session
    ) {
        m_process = process;
        m_output = output;
        m_errors = errors;
        m_session = session;
    }

    public ValueTask DisposeAsync() => CloseAsync();

    internal Guid sessionID => m_session.sessionID;
    internal string projectDirectory => m_session.projectDirectory;

    internal CliProcess Attach(params string[] arguments)
        => new(["attach", "--session", sessionID.ToString("D"), .. arguments]);

    internal void RetainFailureOutput(Action<string, string> write) => m_writeFailureOutput = write;

    internal async ValueTask CloseAsync()
    {
        if (m_closed)
        {
            return;
        }
        m_closed = true;
        try
        {
            if (!await EditorWindowClose.RequestAsync(m_process))
            {
                if (m_process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"Editor exited before close ({m_process.ExitCode}).\n{await m_errors}\n{await m_output}"
                    );
                }
                throw new InvalidOperationException("The owned Editor did not accept a normal window close.");
            }
            await m_process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
            if (m_process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Editor exit {m_process.ExitCode}.\n{await m_errors}\n{await m_output}");
            }
            if (m_editorAutomationSessions.Discover(EditorAutomationSessions.defaultDirectory)
                .Any(candidate => candidate.sessionID == sessionID)
            ) {
                throw new InvalidOperationException("The Editor did not retire its discovery record.");
            }
        }
        finally
        {
            NativeProcessTestHost.TerminateIfRunning(m_process);
            m_process.Dispose();
            if (m_writeFailureOutput is { } write)
            {
                write("Editor stdout", m_output.IsCompletedSuccessfully ? await m_output : "(unavailable)");
                write("Editor stderr", m_errors.IsCompletedSuccessfully ? await m_errors : "(unavailable)");
            }
        }
    }

    internal static async Task<EditorProcess> OpenAsync(string project)
    {
        Directory.CreateDirectory(project);
        (Process process, Task<string> errors) = new EditorExecutable().Start(redirectInput: false, project);
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            var sessions = new EditorAutomationSessions();
            while (!process.HasExited && elapsed.Elapsed < TimeSpan.FromMinutes(2))
            {
                EditorAutomationSession? session = sessions.Discover(EditorAutomationSessions.defaultDirectory)
                    .SingleOrDefault(candidate => candidate.processID == process.Id && candidate.projectDirectory == project);
                if (session is not null)
                {
                    return new EditorProcess(process, output, errors, session);
                }
                await Task.Delay(50);
            }
            NativeProcessTestHost.TerminateIfRunning(process);
            throw new InvalidOperationException(
                $"The Editor stopped or timed out before publishing a session (exit {process.ExitCode}).\n{await errors}\n{await output}"
            );
        }
        catch
        {
            NativeProcessTestHost.TerminateIfRunning(process);
            process.Dispose();
            throw;
        }
    }

    internal static async Task AssertProjectLockedAsync(string project)
    {
        (Process process, Task<string> errors) = new EditorExecutable().Start(redirectInput: false, project);
        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
                string failure = await errors;
                Assert.True(process.ExitCode == 1, $"Exit {process.ExitCode}.\n{failure}\n{await output}");
                Assert.Contains("project.lock", failure, StringComparison.Ordinal);
            }
            finally
            {
                NativeProcessTestHost.TerminateIfRunning(process);
            }
        }
    }
}
