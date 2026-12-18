using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Inno.Core.IO;

/// <summary>
/// Reads opaque file revisions within one volume journal, using content hashes when revision data is unavailable.
/// </summary>
public sealed class FileRevisionReader
{
    private const uint QUERY_USN_JOURNAL = 0x0009_00F4;
    private const uint READ_FILE_USN_DATA = 0x0009_00EB;

    private readonly string m_root;
    private readonly string? m_journal;

    /// <summary>
    /// Starts a capture on the volume containing the absolute path.
    /// </summary>
    /// <param name="path">
    /// Absolute path anchoring the revision comparison.
    /// </param>
    public FileRevisionReader(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Revision capture requires an absolute path.", nameof(path));
        }
        m_root = Path.GetPathRoot(path)!;
        m_journal = GetJournal(m_root);
    }

    /// <summary>
    /// Gets whether this capture can use filesystem revisions.
    /// </summary>
    public bool hasJournal => m_journal is not null;

    /// <summary>
    /// Captures one path while excluding writers. Compare the result only for the same path.
    /// </summary>
    /// <param name="path">
    /// Absolute path of the current file.
    /// </param>
    /// <returns>
    /// An opaque journal-qualified revision or SHA-256 content identity.
    /// </returns>
    public string Read(string path)
    {
        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (m_journal is not null && Path.GetPathRoot(path) == m_root && GetRevision(handle) is string revision)
        {
            return m_journal + "/" + revision + "/" + RandomAccess.GetLength(handle);
        }
        using var input = new FileStream(handle, FileAccess.Read);
        return "content/" + Convert.ToHexString(SHA256.HashData(input));
    }

    /// <summary>
    /// Rejects a capture spanning a journal replacement or loss.
    /// </summary>
    /// <exception cref="IOException">
    /// The volume no longer provides the original journal.
    /// </exception>
    public void Verify()
    {
        if (m_journal is not null && m_journal != GetJournal(m_root))
        {
            throw new IOException("The file revision journal changed during capture.");
        }
    }

    private static string? GetJournal(string root)
    {
        if (!OperatingSystem.IsWindows() || root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveFormat != "NTFS")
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

    private static string? GetRevision(SafeFileHandle file)
    {
        // Query every current member, including files outside the initial directory. A journal cursor alone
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
