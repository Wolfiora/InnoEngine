using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inno.Build.Toolchains;
using Inno.Scripting.Compiler;

namespace Inno.Build;

/// <summary>
/// Retains one successful installed-pack evaluation for a single authoring project.
/// </summary>
internal sealed class InstalledScriptFramework
{
    private readonly string m_selection;
    private readonly FileStamp[] m_files;
    private readonly DirectoryStamp[] m_directories;

    private InstalledScriptFramework(
        string selection,
        ScriptCompilationInputs inputs,
        FileStamp[] files,
        DirectoryStamp[] directories
    ) {
        m_selection = selection;
        m_files = files;
        m_directories = directories;
        this.inputs = inputs;
    }

    internal ScriptCompilationInputs inputs { get; }

    internal bool IsCurrent(string? selection)
        => m_selection == selection
           && m_directories.All(static stamp => stamp.modified == Directory.GetLastWriteTimeUtc(stamp.path))
           && m_files.All(static stamp => stamp == new FileStamp(new FileInfo(stamp.path)))
           && inputs.frameworkReferences.All(File.Exists);

    private readonly record struct DirectoryStamp(
        string path,
        DateTime modified
    );

    private readonly record struct FileStamp(
        string path,
        long length,
        DateTime modified,
        DateTime created
    ) {
        internal FileStamp(FileInfo file)
            : this(file.FullName, file.Exists ? file.Length : -1, file.LastWriteTimeUtc, file.CreationTimeUtc) {}
    }

    internal sealed class Resolver
    {
        internal string? ReadSelectionKey(
            string dotnetHost,
            string requests
        ) {
            if (!Path.IsPathFullyQualified(dotnetHost))
            {
                return null;
            }

            var host = new FileInfo(dotnetHost);
            string installation = host.DirectoryName!;
            string sdks = Path.Combine(installation, "sdk");
            if (!host.Exists || (host.Attributes & FileAttributes.ReparsePoint) != 0 || !Directory.Exists(sdks))
            {
                return null;
            }

            string userExtensions = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "MSBuild"
            );
            if (Directory.Exists(userExtensions))
            {
                return null;
            }

            string? globalJson = null;
            for (var directory = new DirectoryInfo(requests); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.rsp"))
                    || File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props"))
                ) {
                    return null;
                }

                string config = Path.Combine(directory.FullName, "global.json");
                if (File.Exists(config))
                {
                    if (globalJson is not null)
                    {
                        return null;
                    }
                    globalJson = config;
                }
            }

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append(host.FullName);
            Append(host.Length.ToString(CultureInfo.InvariantCulture));
            Append(host.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            Append(Directory.GetLastWriteTimeUtc(sdks).Ticks.ToString(CultureInfo.InvariantCulture));
            Append(Directory.GetLastWriteTimeUtc(Path.Combine(installation, "host", "fxr")).Ticks.ToString(CultureInfo.InvariantCulture));
            if (globalJson is not null)
            {
                try
                {
                    byte[] content = File.ReadAllBytes(globalJson);
                    using JsonDocument config = JsonDocument.Parse(
                        content,
                        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }
                    );
                    if (config.RootElement.ValueKind != JsonValueKind.Object
                        || (config.RootElement.TryGetProperty("sdk", out JsonElement sdk)
                            && (sdk.ValueKind != JsonValueKind.Object || sdk.TryGetProperty("paths", out _)))
                    ) {
                        return null;
                    }

                    Append(globalJson);
                    Append(File.GetLastWriteTimeUtc(globalJson).Ticks.ToString(CultureInfo.InvariantCulture));
                    hash.AppendData(SHA256.HashData(content));
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Let the selected SDK interpret unsupported or unreadable configuration.
                    return null;
                }
            }

            if (!AppendEnvironment(hash))
            {
                return null;
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());

            void Append(string value)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(value));
                hash.AppendData([0]);
            }
        }

        internal bool AppendEnvironment(IncrementalHash hash)
        {
            bool reusable = true;
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables()
                .Cast<DictionaryEntry>()
                .OrderBy(static entry => (string)entry.Key, StringComparer.Ordinal)
            ) {
                string name = (string)variable.Key;
                if (name.StartsWith("Custom", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("MSBuildUserExtensionsPath", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("DirectoryPackagesPropsPath", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("MSBuildProjectExtensionsPath", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("NetCoreTargetingPackRoot", StringComparison.OrdinalIgnoreCase)
                ) {
                    reusable = false;
                }
                hash.AppendData(Encoding.UTF8.GetBytes(name));
                hash.AppendData([0]);
                hash.AppendData(Encoding.UTF8.GetBytes((string)variable.Value!));
                hash.AppendData([0]);
            }
            return reusable;
        }

        internal InstalledScriptFramework? TryCreate(
            DotNetSdkDescriptor sdk,
            string selection,
            ScriptCompilationInputs inputs
        ) {
            string installation = Path.GetDirectoryName(sdk.hostPath)!;
            string sdkDirectory = Path.Combine(installation, "sdk", sdk.sdkIdentity);
            if (!Path.GetFullPath(sdk.cliPath).Equals(Path.Combine(sdkDirectory, "dotnet.dll"), StringComparison.Ordinal)
                || (File.GetAttributes(sdkDirectory) & FileAttributes.ReparsePoint) != 0
            ) {
                return null;
            }

            string packs = Path.Combine(installation, "packs");
            var packDirectories = new HashSet<string>(StringComparer.Ordinal) { packs };
            var packDataDirectories = new HashSet<string>(StringComparer.Ordinal);
            foreach (string reference in inputs.frameworkReferences)
            {
                string[] segments = Path.GetRelativePath(packs, reference).Split(Path.DirectorySeparatorChar);
                if (segments.Length != 5 || segments[0] == ".." || segments[2] != "ref")
                {
                    return null;
                }
                string pack = Path.Combine(packs, segments[0]);
                packDirectories.Add(pack);
                packDataDirectories.Add(Path.Combine(pack, segments[1], "data"));
            }

            string sdkTargets = Path.Combine(sdkDirectory, "Sdks", "Microsoft.NET.Sdk", "targets");
            string[] directories = [sdkDirectory, sdkTargets, .. packDataDirectories];
            if (directories.Any(static directory => !Directory.Exists(directory)))
            {
                return null;
            }

            return new InstalledScriptFramework(
                selection,
                inputs,
                directories.SelectMany(static directory => Directory.EnumerateFiles(directory))
                    .Select(static path => new FileStamp(new FileInfo(path)))
                    .ToArray(),
                directories.Concat(packDirectories)
                    .Select(static directory => new DirectoryStamp(directory, Directory.GetLastWriteTimeUtc(directory)))
                    .ToArray()
            );
        }
    }
}
