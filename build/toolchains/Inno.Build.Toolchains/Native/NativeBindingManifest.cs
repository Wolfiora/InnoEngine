using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed record NativeBindingManifest(
    int schema,
    string componentID,
    string targetID,
    string abi,
    string runtime,
    string library,
    string linkage,
    string importMode,
    string packageVersion,
    string profile,
    string[] optionInputs,
    string[] includes,
    string sourceIdentity,
    SortedDictionary<string, string> outputs
) {
    internal const string FILE_NAME = "binding.json";

    private static readonly JsonSerializerOptions OPTIONS = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    internal byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(this, OPTIONS);

    internal static NativeBindingManifest Read(string directory)
        => JsonSerializer.Deserialize<NativeBindingManifest>(File.ReadAllBytes(Path.Combine(directory, FILE_NAME)), OPTIONS)
           ?? throw new InvalidDataException("Missing binding metadata in " + directory);

    internal static IEnumerable<string> Enumerate(string directory)
    {
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException("A binding directory cannot be a link: " + directory);
        }
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Linked binding input: " + entry);
            }
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                foreach (string child in Enumerate(entry))
                {
                    yield return child;
                }
            }
            else
            {
                yield return entry;
            }
        }
    }

    internal static SortedDictionary<string, string> Inventory(
        string directory,
        CancellationToken cancellationToken
    ) {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Enumerate(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.GetRelativePath(directory, file).Replace('\\', '/');
            if (!names.Add(path) || path.Contains(':'))
            {
                throw new InvalidDataException("Ambiguous binding output: " + path);
            }
            if (path != FILE_NAME)
            {
                using FileStream stream = File.OpenRead(file);
                files.Add(path, Convert.ToHexStringLower(SHA256.HashData(stream)));
            }
        }
        return files;
    }

    internal static string Resolve(
        string root,
        string relative
    ) {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.Contains('\\')
            || relative.Split('/').Any(static segment => segment is "" or "." or "..")
        ) {
            throw new InvalidDataException("Expected a portable binding path: " + relative);
        }
        string path = root;
        foreach (string segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Binding inputs cannot cross links: " + path);
            }
        }
        return path;
    }
}
