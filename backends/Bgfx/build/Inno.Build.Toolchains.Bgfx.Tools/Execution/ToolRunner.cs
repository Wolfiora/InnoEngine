using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Native.LibraryLoading;

namespace Inno.Build.Toolchains.Bgfx.Tools;

/// <summary>
/// Runs bgfx tool executables from the native output with argument-safe process invocation.
/// </summary>
public sealed class ToolRunner
{
    private readonly IReadOnlyDictionary<BgfxTool, string>? m_executables;
    private readonly string? m_includesDirectory;
    private readonly IToolchainWorkspaceProvider m_workspaces;

    /// <summary>
    /// Creates a runner for tools explicitly deployed with the current application.
    /// Resolution is deferred until execution; constructing a compiler does not start or discover a process.
    /// </summary>
    /// <param name="workspaces">
    /// Explicit execution path policy, or null for physical execution.
    /// </param>
    public ToolRunner(IToolchainWorkspaceProvider? workspaces = null)
    {
        m_workspaces = workspaces ?? new PhysicalToolchainWorkspaceProvider();
    }

    /// <summary>
    /// Freezes executables selected and validated by the host's toolchain operation.
    /// </summary>
    /// <param name="executables">
    /// Tool identities mapped to existing absolute executable paths; the collection is copied.
    /// </param>
    /// <param name="includesDirectory">
    /// The absolute shader include directory belonging to the same protected tool product.
    /// </param>
    /// <param name="workspaces">
    /// Explicit execution path policy, or null for physical execution.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An identity is unsupported or an executable path is relative.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// A declared executable is unavailable.
    /// </exception>
    public ToolRunner(
        IReadOnlyDictionary<BgfxTool, string> executables,
        string includesDirectory,
        IToolchainWorkspaceProvider? workspaces = null
    ) {
        m_workspaces = workspaces ?? new PhysicalToolchainWorkspaceProvider();
        ArgumentNullException.ThrowIfNull(executables);
        ArgumentException.ThrowIfNullOrWhiteSpace(includesDirectory);
        if (!Path.IsPathFullyQualified(includesDirectory) || !Directory.Exists(includesDirectory))
        {
            throw new ArgumentException("The selected shader include directory must exist at an absolute path.", nameof(includesDirectory));
        }
        Dictionary<BgfxTool, string> snapshot = [];
        foreach ((BgfxTool tool, string path) in executables)
        {
            if (!Enum.IsDefined(tool) || !Path.IsPathFullyQualified(path))
            {
                throw new ArgumentException(
                    "A tool runner requires supported identities and absolute executable paths.",
                    nameof(executables)
                );
            }
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("A selected BGFX executable is unavailable.", path);
            }
            snapshot.Add(tool, Path.GetFullPath(path));
        }
        m_executables = new ReadOnlyDictionary<BgfxTool, string>(snapshot);
        m_includesDirectory = Path.GetFullPath(includesDirectory);
    }

    /// <summary>
    /// Executes the configured workflow and returns its process outcome.
    /// </summary>
    /// <param name="tool">
    /// Tool to execute.
    /// </param>
    /// <param name="arguments">
    /// Individual command-line arguments without shell quoting.
    /// </param>
    /// <param name="workingDirectory">
    /// Optional working directory; defaults to <see cref="AppContext.BaseDirectory"/>.
    /// </param>
    /// <returns>
    /// The exit code and captured output.
    /// </returns>
    public ToolRunResult Run(
        BgfxTool tool,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null
    ) => RunAsync(tool, arguments, workingDirectory).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Runs the external tool asynchronously and captures its complete process outcome.
    /// </summary>
    /// <param name="tool">
    /// Tool to execute.
    /// </param>
    /// <param name="arguments">
    /// Individual command-line arguments without shell quoting.
    /// </param>
    /// <param name="workingDirectory">
    /// Optional working directory; defaults to <see cref="AppContext.BaseDirectory"/>.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation that terminates the child process tree.
    /// </param>
    /// <returns>
    /// The exit code and captured output.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the requested bgfx tool cannot be resolved.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the native process cannot be started.
    /// </exception>
    /// <exception cref="System.ComponentModel.Win32Exception">
    /// The operating system rejected process creation.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation stopped the process tree and all redirected output has been drained.
    /// </exception>
    public async ValueTask<ToolRunResult> RunAsync(
        BgfxTool tool,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        cancellationToken.ThrowIfCancellationRequested();
        string toolPath = ResolveToolPath(tool);
        using ToolchainWorkingDirectory execution = await m_workspaces.OpenAsync(
            Path.GetDirectoryName(toolPath)!,
            cancellationToken
        ).ConfigureAwait(false);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(execution.toolPath, Path.GetFileName(toolPath)),
            WorkingDirectory = workingDirectory ?? AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            ArgumentNullException.ThrowIfNull(argument);
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        StreamReader standardOutputReader;
        StreamReader standardErrorReader;
        if (OperatingSystem.IsWindows())
        {
            (process, standardOutputReader, standardErrorReader) = WindowsProcessLauncher.Start(startInfo);
        }
        else
        {
            process = Process.Start(startInfo)
                      ?? throw new InvalidOperationException($"Failed to start tool: {toolPath}");
            standardOutputReader = process.StandardOutput;
            standardErrorReader = process.StandardError;
        }

        using (process)
        using (standardOutputReader)
        using (standardErrorReader)
        {
            Task<string> standardOutput = standardOutputReader.ReadToEndAsync();
            Task<string> standardError = standardErrorReader.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                return new ToolRunResult(
                    process.ExitCode,
                    await standardOutput.ConfigureAwait(false),
                    await standardError.ConfigureAwait(false)
                );
            }
            catch
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // Exit can race with cancellation before the process tree is stopped.
                }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(standardOutput, standardError).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Observe both readers before preserving the original operation failure.
                }
                throw;
            }
        }
    }

    internal string ResolveShaderInclude(string name)
    {
        if (name is not ("bgfx_shader.sh" or "bgfx_compute.sh"))
        {
            throw new ArgumentException("The shader include is not part of this backend's declared tool product.", nameof(name));
        }
        string path = m_includesDirectory is null ? NativeDllLoader.FindNativeFile(name) : Path.Combine(m_includesDirectory, name);
        return File.Exists(path) ? path : throw new FileNotFoundException("A selected shader include is unavailable.", path);
    }

    private string ResolveToolPath(BgfxTool tool)
    {
        if (m_executables is not null)
        {
            return m_executables.TryGetValue(tool, out string? executable)
                   ? executable
                   : throw new FileNotFoundException($"The selected distribution has no '{tool}' executable.");
        }
        string name = tool.ToString().ToLowerInvariant();
        return NativeDllLoader.FindNativeFile(name);
    }
}
