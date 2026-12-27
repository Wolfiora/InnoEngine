using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Core.Jobs;

namespace Inno.Build.Tasks;

// Membership and revision are separate. A rename, a new shadowing header or a removed output
// invalidates the selection even if every remaining file still has its original revision.
internal sealed class DevelopmentFileSet
{
    private readonly JobResourceClient m_jobs = new();
    private readonly FileRevisionReader m_reader;
    private readonly string m_volume;
    private readonly HashSet<string> m_files = new(StringComparer.Ordinal);
    private readonly List<string> m_declarations = [];

    internal DevelopmentFileSet(
        FileRevisionReader reader,
        string root
    ) {
        m_reader = reader;
        m_volume = Path.GetPathRoot(root)!;
    }

    internal void Declare(string value) => m_declarations.Add(value);

    internal void Add(string path) => m_files.Add(Path.GetFullPath(path));

    internal void Include(
        string directory,
        DevelopmentFileSet? sources = null,
        bool excludeBuildOutputs = false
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
                if (!excludeBuildOutputs || item.Name is not ("bin" or "obj"))
                {
                    Include(item.FullName, sources, excludeBuildOutputs);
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

    internal void ReadProperties(
        ManagedBuildProperties properties,
        CancellationToken cancellationToken
    ) {
        foreach (string path in m_files)
        {
            if (Path.GetExtension(path).ToLowerInvariant() is ".props" or ".targets" or ".csproj" or ".proj"
                or ".user" or ".rsp" or ".config"
            ) {
                cancellationToken.ThrowIfCancellationRequested();
                properties.Include(path);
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
                revisions[index] = m_reader.Read(path);
            }
        );
        m_reader.Verify();
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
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
