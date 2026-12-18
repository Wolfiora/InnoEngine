using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Inno.Build.WindowsX64;

public sealed partial class WindowsX64NativeToolchainProvider
{
    private const uint QUERY_USN_JOURNAL = 0x0009_00F4;
    private const uint READ_FILE_USN_DATA = 0x0009_00EB;

    /// <inheritdoc/>
    public string? GetJournal(string root)
    {
        if (root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveFormat != "NTFS")
        {
            return null;
        }
        using SafeFileHandle volume = CreateFile(root, 0, 7, 0, 3, 0x0200_0000, 0);
        var data = new byte[128];
        if (volume.IsInvalid || !DeviceIoControl(volume, QUERY_USN_JOURNAL, 0, 0, data, (uint)data.Length, out uint size, 0)
            || size < 56 || BitConverter.ToUInt64(data) == 0
        ) {
            return null;
        }
        return Convert.ToHexString(data.AsSpan(0, 8));
    }

    /// <inheritdoc/>
    public string? GetRevision(SafeFileHandle file)
    {
        // Query every current member, including files outside the checkout. A journal cursor alone
        // cannot establish the state of an open writer or a path replaced through a hard link.
        var record = new byte[1024];
        if (!DeviceIoControl(file, READ_FILE_USN_DATA, 0, 0, record, (uint)record.Length, out uint size, 0)
            || size < 60 || BitConverter.ToUInt16(record, 4) != 2 || BitConverter.ToInt64(record, 24) <= 0
        ) {
            return null;
        }
        return Convert.ToHexString(record.AsSpan(8, 24));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string path,
        uint access,
        uint sharing,
        nint security,
        uint creation,
        uint flags,
        nint template
    );

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint operation,
        nint input,
        uint inputSize,
        [Out] byte[] output,
        uint outputSize,
        out uint written,
        nint overlapped
    );
}
