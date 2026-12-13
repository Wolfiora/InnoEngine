using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Inno.Build.Toolchains.Bgfx.Tools;

internal static class WindowsProcessLauncher
{
    private const int MAX_PATH = 260;
    private const int STANDARD_INPUT_HANDLE = -10;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x0000_0400;
    private const uint CREATE_NO_WINDOW = 0x0800_0000;
    private const uint CREATE_SUSPENDED = 0x0000_0004;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x0008_0000;
    private const uint STARTF_USESTDHANDLES = 0x0000_0100;
    private const uint HANDLE_FLAG_INHERIT = 0x0000_0001;
    private const uint DUPLICATE_SAME_ACCESS = 0x0000_0002;
    private const uint GENERIC_READ = 0x8000_0000;
    private const uint FILE_SHARE_READ = 0x0000_0001;
    private const uint FILE_SHARE_WRITE = 0x0000_0002;
    private const uint OPEN_EXISTING = 3;
    private const uint PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x0002_0002;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_FAILED = 0xFFFF_FFFF;
    private const uint INFINITE = 0xFFFF_FFFF;
    private const uint TERMINATION_EXIT_CODE = 1;
    private const int PIPE_BUFFER_SIZE = 4096;

    internal static (Process process, StreamReader standardOutput, StreamReader standardError) Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The explicit-application-name launcher requires Windows.");
        }
        if (startInfo.UseShellExecute
            || startInfo.RedirectStandardInput
            || !startInfo.RedirectStandardOutput
            || !startInfo.RedirectStandardError
        ) {
            throw new InvalidOperationException("The BGFX launcher requires redirected output and shell execution disabled.");
        }

        SafeFileHandle? standardOutputRead = null;
        SafeFileHandle? standardOutputWrite = null;
        SafeFileHandle? standardErrorRead = null;
        SafeFileHandle? standardErrorWrite = null;
        SafeFileHandle? standardInput = null;
        FileStream? standardOutputStream = null;
        FileStream? standardErrorStream = null;
        StreamReader? standardOutputReader = null;
        StreamReader? standardErrorReader = null;
        Process? process = null;
        nint attributeList = nint.Zero;
        nint inheritedHandles = nint.Zero;
        nint processHandle = nint.Zero;
        nint threadHandle = nint.Zero;
        bool attributeListInitialized = false;
        bool processCreated = false;
        bool processResumed = false;

        try
        {
            var pipeSecurity = new SecurityAttributes
            {
                length = Marshal.SizeOf<SecurityAttributes>(),
                inheritHandle = true
            };
            if (!CreatePipe(out standardOutputRead, out standardOutputWrite, ref pipeSecurity, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The standard output pipe could not be created.");
            }
            SetReadHandleNonInheritable(
                standardOutputRead ?? throw new InvalidOperationException("The standard output read handle is unavailable.")
            );
            if (!CreatePipe(out standardErrorRead, out standardErrorWrite, ref pipeSecurity, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The standard error pipe could not be created.");
            }
            SetReadHandleNonInheritable(
                standardErrorRead ?? throw new InvalidOperationException("The standard error read handle is unavailable.")
            );
            standardInput = DuplicateStandardInput();
            SafeFileHandle standardInputHandle = standardInput
                                                 ?? throw new InvalidOperationException("The standard input handle is unavailable.");
            SafeFileHandle standardOutputWriteHandle = standardOutputWrite
                                                       ?? throw new InvalidOperationException(
                                                           "The standard output write handle is unavailable."
                                                       );
            SafeFileHandle standardErrorWriteHandle = standardErrorWrite
                                                      ?? throw new InvalidOperationException(
                                                          "The standard error write handle is unavailable."
                                                      );
            CreateHandleList(
                standardInputHandle,
                standardOutputWriteHandle,
                standardErrorWriteHandle,
                out attributeList,
                out inheritedHandles
            );
            attributeListInitialized = true;

            var startup = new StartupInfoEx
            {
                startupInfo = new StartupInfo
                {
                    cb = (uint)Marshal.SizeOf<StartupInfoEx>(),
                    dwFlags = STARTF_USESTDHANDLES,
                    hStdInput = standardInputHandle.DangerousGetHandle(),
                    hStdOutput = standardOutputWriteHandle.DangerousGetHandle(),
                    hStdError = standardErrorWriteHandle.DangerousGetHandle()
                },
                attributeList = attributeList
            };
            var commandLine = new StringBuilder(BuildCommandLine(startInfo));
            string environment = string.Join(
                '\0',
                startInfo.Environment
                    .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(static pair => $"{pair.Key}={pair.Value}")
            ) + "\0\0";
            if (!CreateProcessW(
                ToApplicationName(startInfo.FileName),
                commandLine,
                nint.Zero,
                nint.Zero,
                true,
                (startInfo.CreateNoWindow ? CREATE_NO_WINDOW : 0)
                | CREATE_SUSPENDED
                | EXTENDED_STARTUPINFO_PRESENT
                | CREATE_UNICODE_ENVIRONMENT,
                environment,
                startInfo.WorkingDirectory,
                ref startup,
                out ProcessInformation information
            )
            ) {
                int nativeErrorCode = Marshal.GetLastWin32Error();
                string nativeErrorMessage = new Win32Exception(nativeErrorCode).Message;
                throw new Win32Exception(
                    nativeErrorCode,
                    $"Failed to start tool: {startInfo.FileName} (Win32 {nativeErrorCode}: {nativeErrorMessage})"
                );
            }

            processCreated = true;
            processHandle = information.process;
            threadHandle = information.thread;
            DeleteProcThreadAttributeList(attributeList);
            attributeListInitialized = false;
            Marshal.FreeHGlobal(attributeList);
            attributeList = nint.Zero;
            Marshal.FreeHGlobal(inheritedHandles);
            inheritedHandles = nint.Zero;

            standardOutputWriteHandle.Dispose();
            standardOutputWrite = null;
            standardErrorWriteHandle.Dispose();
            standardErrorWrite = null;
            standardInputHandle.Dispose();
            standardInput = null;

            uint processID = GetProcessId(processHandle);
            if (processID == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The created process identity is unavailable.");
            }
            if (processID != information.processID)
            {
                throw new InvalidOperationException("The created process handle changed identity during attachment.");
            }

            process = Process.GetProcessById(checked((int)processID));
            if (GetProcessId(process.Handle) != processID)
            {
                throw new InvalidOperationException("The attached process does not match the created process handle.");
            }

            standardOutputStream = new FileStream(
                standardOutputRead ?? throw new InvalidOperationException("The standard output read handle is unavailable."),
                FileAccess.Read,
                PIPE_BUFFER_SIZE,
                isAsync: false
            );
            standardOutputRead = null;
            standardOutputReader = CreateReader(
                standardOutputStream ?? throw new InvalidOperationException("The standard output stream is unavailable."),
                startInfo.StandardOutputEncoding
            );
            standardOutputStream = null;
            standardErrorStream = new FileStream(
                standardErrorRead ?? throw new InvalidOperationException("The standard error read handle is unavailable."),
                FileAccess.Read,
                PIPE_BUFFER_SIZE,
                isAsync: false
            );
            standardErrorRead = null;
            standardErrorReader = CreateReader(
                standardErrorStream ?? throw new InvalidOperationException("The standard error stream is unavailable."),
                startInfo.StandardErrorEncoding
            );
            standardErrorStream = null;

            if (ResumeThread(threadHandle) == WAIT_FAILED)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The created process could not be resumed.");
            }
            processResumed = true;
            CloseNativeHandle(ref processHandle);
            CloseNativeHandle(ref threadHandle);

            Process completedProcess = process ?? throw new InvalidOperationException("The process could not be attached.");
            StreamReader completedStandardOutput = standardOutputReader
                                                   ?? throw new InvalidOperationException("The standard output reader is unavailable.");
            StreamReader completedStandardError = standardErrorReader
                                                  ?? throw new InvalidOperationException("The standard error reader is unavailable.");
            process = null;
            standardOutputReader = null;
            standardErrorReader = null;
            return (completedProcess, completedStandardOutput, completedStandardError);
        }
        catch (Exception startFailure)
        {
            Exception? cleanupFailure = CleanupStartFailure(
                process,
                processHandle,
                processCreated,
                processResumed,
                standardOutputReader,
                standardErrorReader,
                standardOutputStream,
                standardErrorStream
            );
            if (cleanupFailure is not null)
            {
                throw new AggregateException(startFailure, cleanupFailure);
            }
            throw;
        }
        finally
        {
            if (attributeListInitialized)
            {
                DeleteProcThreadAttributeList(attributeList);
            }
            if (attributeList != nint.Zero) Marshal.FreeHGlobal(attributeList);
            if (inheritedHandles != nint.Zero) Marshal.FreeHGlobal(inheritedHandles);
            CloseHandleIfOpen(ref threadHandle);
            CloseHandleIfOpen(ref processHandle);
            standardOutputReader?.Dispose();
            standardErrorReader?.Dispose();
            standardOutputStream?.Dispose();
            standardErrorStream?.Dispose();
            standardOutputRead?.Dispose();
            standardOutputWrite?.Dispose();
            standardErrorRead?.Dispose();
            standardErrorWrite?.Dispose();
            standardInput?.Dispose();
            process?.Dispose();
        }
    }

    private static StreamReader CreateReader(
        FileStream stream,
        Encoding? encoding
    ) => new(
        stream,
        encoding ?? Console.OutputEncoding,
        detectEncodingFromByteOrderMarks: true,
        bufferSize: PIPE_BUFFER_SIZE
    );

    private static void SetReadHandleNonInheritable(SafeFileHandle readHandle)
    {
        if (!SetHandleInformation(readHandle, HANDLE_FLAG_INHERIT, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "A redirected read handle could not be isolated.");
        }
    }

    private static SafeFileHandle DuplicateStandardInput()
    {
        nint input = GetStdHandle(STANDARD_INPUT_HANDLE);
        if (input == nint.Zero || input == new nint(-1))
        {
            var security = new SecurityAttributes
            {
                length = Marshal.SizeOf<SecurityAttributes>(),
                inheritHandle = true
            };
            SafeFileHandle nullInput = CreateFileW(
                "NUL",
                GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                ref security,
                OPEN_EXISTING,
                0,
                nint.Zero
            );
            if (nullInput.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The standard input handle is unavailable.");
            }
            return nullInput;
        }

        if (!DuplicateHandle(
            GetCurrentProcess(),
            input,
            GetCurrentProcess(),
            out SafeFileHandle duplicate,
            0,
            true,
            DUPLICATE_SAME_ACCESS
        )
        ) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The standard input handle could not be duplicated.");
        }
        return duplicate;
    }

    private static void CreateHandleList(
        SafeFileHandle standardInput,
        SafeFileHandle standardOutput,
        SafeFileHandle standardError,
        out nint attributeList,
        out nint inheritedHandles
    ) {
        nint attributeListSize = nint.Zero;
        InitializeProcThreadAttributeList(nint.Zero, 1, 0, ref attributeListSize);
        if (attributeListSize == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The inherited handle list could not be sized.");
        }
        attributeList = nint.Zero;
        inheritedHandles = nint.Zero;
        bool initialized = false;
        try
        {
            attributeList = Marshal.AllocHGlobal(attributeListSize);
            inheritedHandles = Marshal.AllocHGlobal(nint.Size * 3);
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The inherited handle list could not be initialized.");
            }
            initialized = true;
            Marshal.Copy(
                [standardInput.DangerousGetHandle(), standardOutput.DangerousGetHandle(), standardError.DangerousGetHandle()],
                0,
                inheritedHandles,
                3
            );
            if (!UpdateProcThreadAttribute(
                attributeList,
                0,
                new nint(PROC_THREAD_ATTRIBUTE_HANDLE_LIST),
                inheritedHandles,
                new nint(nint.Size * 3),
                nint.Zero,
                nint.Zero
            )
            ) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The inherited handle list could not be applied.");
            }
        }
        catch
        {
            if (initialized) DeleteProcThreadAttributeList(attributeList);
            Marshal.FreeHGlobal(attributeList);
            Marshal.FreeHGlobal(inheritedHandles);
            attributeList = nint.Zero;
            inheritedHandles = nint.Zero;
            throw;
        }
    }

    private static string BuildCommandLine(ProcessStartInfo startInfo)
    {
        var commandLine = new StringBuilder(QuoteArgument(startInfo.FileName));
        foreach (string argument in startInfo.ArgumentList)
        {
            commandLine.Append(' ');
            commandLine.Append(QuoteArgument(argument));
        }
        return commandLine.ToString();
    }

    private static string ToApplicationName(string path)
    {
        if (path.StartsWith("\\\\?\\", StringComparison.Ordinal)
            || path.StartsWith("\\\\.\\", StringComparison.Ordinal)
        ) {
            return path;
        }
        if (path.Length < MAX_PATH)
        {
            return path;
        }
        if (path.StartsWith("\\\\", StringComparison.Ordinal))
        {
            return "\\\\?\\UNC\\" + path[2..];
        }
        return "\\\\?\\" + path;
    }

    private static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\r', '\v', '"']) < 0)
        {
            return argument;
        }

        var quoted = new StringBuilder(argument.Length + 2);
        quoted.Append('"');
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            if (character == '"')
            {
                quoted.Append('\\', backslashes * 2 + 1);
                quoted.Append('"');
                backslashes = 0;
                continue;
            }
            quoted.Append('\\', backslashes);
            quoted.Append(character);
            backslashes = 0;
        }
        quoted.Append('\\', backslashes * 2);
        quoted.Append('"');
        return quoted.ToString();
    }

    private static Exception? CleanupStartFailure(
        Process? process,
        nint processHandle,
        bool processCreated,
        bool processResumed,
        StreamReader? standardOutput,
        StreamReader? standardError,
        FileStream? standardOutputStream,
        FileStream? standardErrorStream
    ) {
        List<Exception> failures = [];
        if (!processResumed && processCreated && processHandle != nint.Zero)
        {
            try
            {
                if (!TerminateProcess(processHandle, TERMINATION_EXIT_CODE))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (WaitForSingleObject(processHandle, 0) != WAIT_OBJECT_0)
                    {
                        throw new Win32Exception(error, "The partially started process could not be terminated.");
                    }
                }
                if (WaitForSingleObject(processHandle, INFINITE) != WAIT_OBJECT_0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The partially started process did not exit.");
                }
            }
            catch (Exception cleanupFailure)
            {
                failures.Add(cleanupFailure);
            }
        }
        else if (process is not null)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
            catch (Exception cleanupFailure)
            {
                failures.Add(cleanupFailure);
            }
        }
        DisposeResource(standardOutput, failures);
        DisposeResource(standardError, failures);
        DisposeResource(standardOutputStream, failures);
        DisposeResource(standardErrorStream, failures);
        if (failures.Count == 0) return null;
        return failures.Count == 1 ? failures[0] : new AggregateException(failures);
    }

    private static void DisposeResource(
        IDisposable? resource,
        List<Exception> failures
    ) {
        if (resource is null) return;
        try
        {
            resource.Dispose();
        }
        catch (Exception failure)
        {
            failures.Add(failure);
        }
    }

    private static void CloseNativeHandle(ref nint handle)
    {
        if (handle == nint.Zero) return;
        if (!CloseHandle(handle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "A native process or thread handle could not be released.");
        }
        handle = nint.Zero;
    }

    private static void CloseHandleIfOpen(ref nint handle)
    {
        if (handle == nint.Zero) return;
        CloseHandle(handle);
        handle = nint.Zero;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(
        out SafeFileHandle readHandle,
        out SafeFileHandle writeHandle,
        ref SecurityAttributes securityAttributes,
        uint size
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(
        SafeFileHandle handle,
        uint mask,
        uint flags
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        ref SecurityAttributes securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(
        nint sourceProcess,
        nint sourceHandle,
        nint targetProcess,
        out SafeFileHandle targetHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint options
    );

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string applicationName,
        StringBuilder commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        string environment,
        string currentDirectory,
        ref StartupInfoEx startupInfo,
        out ProcessInformation processInformation
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        nint attributeList,
        int attributeCount,
        uint flags,
        ref nint size
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        nint attributeList,
        uint flags,
        nint attribute,
        nint value,
        nint size,
        nint previousValue,
        nint returnSize
    );

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint attributeList);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(nint thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(
        nint process,
        uint exitCode
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(
        nint handle,
        uint milliseconds
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int length;
        internal nint securityDescriptor;

        [MarshalAs(UnmanagedType.Bool)]
        internal bool inheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal uint cb;
        internal nint reserved;
        internal nint desktop;
        internal nint title;
        internal uint x;
        internal uint y;
        internal uint xSize;
        internal uint ySize;
        internal uint xCountChars;
        internal uint yCountChars;
        internal uint fillAttribute;
        internal uint dwFlags;
        internal ushort showWindow;
        internal ushort reserved2Size;
        internal nint reserved2;
        internal nint hStdInput;
        internal nint hStdOutput;
        internal nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        internal StartupInfo startupInfo;
        internal nint attributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        internal nint process;
        internal nint thread;
        internal uint processID;
        internal uint threadID;
    }
}
