using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Inno.Build.WindowsX64;

internal sealed class WindowsToolchainDirectory : IDisposable
{
    private const uint MOUNT_POINT_TAG = 0xA000_0003;
    private const uint SET_REPARSE_POINT = 0x0009_00A4;
    private readonly string m_physicalPath;

    internal WindowsToolchainDirectory(
        string physicalPath,
        string alias
    ) {
        m_physicalPath = physicalPath;
        this.toolPath = alias;
        Directory.CreateDirectory(physicalPath);

        // A stable alias keeps CMake and generated project caches valid across build attempts.
        Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
        if (Directory.Exists(alias))
        {
            ValidateAlias();
            return;
        }

        Directory.CreateDirectory(alias);
        try
        {
            byte[] substitute = Encoding.Unicode.GetBytes(
                physicalPath.StartsWith("\\\\", StringComparison.Ordinal)
                ? "\\??\\UNC\\" + physicalPath[2..]
                : "\\??\\" + physicalPath
            );
            byte[] printable = Encoding.Unicode.GetBytes(physicalPath);
            var data = new byte[20 + substitute.Length + printable.Length];
            Write(data, 0, MOUNT_POINT_TAG);
            Write(data, 4, checked((ushort)(data.Length - 8)));
            Write(data, 10, checked((ushort)substitute.Length));
            Write(data, 12, checked((ushort)(substitute.Length + 2)));
            Write(data, 14, checked((ushort)printable.Length));
            substitute.CopyTo(data, 16);
            printable.CopyTo(data, 18 + substitute.Length);

            using SafeFileHandle handle = CreateFile(alias, 0x4000_0000, 7, nint.Zero, 3, 0x0220_0000, nint.Zero);
            if (handle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot open the owned toolchain directory alias.");
            }
            if (!DeviceIoControl(handle, SET_REPARSE_POINT, data, (uint)data.Length, nint.Zero, 0, out _, nint.Zero))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot create the owned toolchain directory alias.");
            }
        }
        catch
        {
            Directory.Delete(alias, recursive: false);
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (toolPath == m_physicalPath || !Directory.Exists(toolPath))
        {
            return;
        }
        ValidateAlias();
        Directory.Delete(toolPath, recursive: false);
    }

    internal string toolPath { get; }

    private void ValidateAlias()
    {
        string? target = new DirectoryInfo(toolPath).LinkTarget;
        if (target is null || !Path.GetFullPath(target).Equals(m_physicalPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Toolchain directory alias '{toolPath}' is occupied by a different directory.");
        }
    }

    private void Write(
        byte[] destination,
        int offset,
        uint value
    ) => BitConverter.GetBytes(value).CopyTo(destination, offset);

    private void Write(
        byte[] destination,
        int offset,
        ushort value
    ) => BitConverter.GetBytes(value).CopyTo(destination, offset);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path,
        uint access,
        uint sharing,
        nint security,
        uint creation,
        uint flags,
        nint template
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint operation,
        byte[] input,
        uint inputSize,
        nint output,
        uint outputSize,
        out uint written,
        nint overlapped
    );
}
