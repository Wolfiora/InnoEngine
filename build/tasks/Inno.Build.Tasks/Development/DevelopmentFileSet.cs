using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Inno.Build.Toolchains;
using Inno.Core.Jobs;

namespace Inno.Build.Tasks;

// Membership and revision are separate. A rename, a new shadowing header or a removed output
// invalidates the selection even if every remaining file still has its original revision.
internal sealed class DevelopmentFileSet
{
    private readonly JobResourceClient m_jobs = new();
    private readonly IBuildFileRevisionProvider m_provider;
    private readonly string m_volume;
    private readonly string m_journal;
    private readonly HashSet<string> m_files = new(StringComparer.Ordinal);
    private readonly List<string> m_declarations = [];

    internal DevelopmentFileSet(
        IBuildFileRevisionProvider provider,
        string root
    ) {
        m_provider = provider;
        m_volume = Path.GetPathRoot(root)!;
        m_journal = provider.GetJournal(m_volume) ?? throw new IOException("No accessible build volume journal.");
    }

    internal void Declare(string value) => m_declarations.Add(value);

    internal void Add(string path) => m_files.Add(Path.GetFullPath(path));

    internal void Include(
        string directory,
        DevelopmentFileSet? sources = null
    ) {
        var root = new DirectoryInfo(directory);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Linked development input directory: " + directory);
        }
        foreach (FileSystemInfo item in root.EnumerateFileSystemInfos())
        {
            if (item is DirectoryInfo)
            {
                if (sources is null || item.Name is not ("bin" or "obj"))
                {
                    Include(item.FullName, sources);
                }
            }
            else if (sources is not null && item.Extension is ".cs" or ".axaml" or ".ishader" or ".ishadersource")
            {
                Declare(item.FullName);
                sources.Add(item.FullName);
            }
            else
            {
                Add(item.FullName);
            }
        }
    }

    internal string Capture(CancellationToken cancellationToken)
    {
        string[] files = m_files.Order(StringComparer.Ordinal).ToArray();
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in files)
        {
            string? parent = Path.GetDirectoryName(path);
            while (parent is not null && parents.Add(parent))
            {
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Unsupported development input link: " + parent);
                }
                parent = Path.GetDirectoryName(parent);
            }
        }
        var revisions = new string[files.Length];
        m_jobs.ForEach(
            Enumerable.Range(0, files.Length),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Environment.ProcessorCount,
                CancellationToken = cancellationToken
            },
            (
                index,
                loop
            ) =>
            {
                string path = files[index];
                if (Path.GetPathRoot(path) != m_volume || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Unsupported development input location: " + path);
                }
                using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                string? revision = m_provider.GetRevision(handle);
                if (revision is null)
                {
                    // A file can predate journaling. Read its actual content under the same write exclusion.
                    using var input = new FileStream(handle, FileAccess.Read);
                    revisions[index] = "content/" + Convert.ToHexString(SHA256.HashData(input));
                    return;
                }
                revisions[index] = revision + "/" + RandomAccess.GetLength(handle);
            }
        );
        if (m_journal != m_provider.GetJournal(m_volume))
        {
            throw new IOException("The build journal changed during input capture.");
        }
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(m_journal);
        foreach (string declaration in m_declarations.Order(StringComparer.Ordinal))
        {
            Append(declaration);
        }
        for (int index = 0; index < files.Length; index++)
        {
            Append(files[index]);
            Append(revisions[index]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());

        void Append(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
    }
}
