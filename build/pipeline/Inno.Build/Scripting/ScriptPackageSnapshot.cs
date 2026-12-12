using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Inno.Build.Toolchains;
using Inno.Scripting.Compiler;

namespace Inno.Build;

internal sealed class ScriptPackageSnapshot
{
    private readonly FileIdentity[] m_content;
    private readonly SdkFileStamp[] m_sdkFiles;

    private ScriptPackageSnapshot(
        string selection,
        ScriptPackageAssets assets,
        FileIdentity[] content,
        SdkFileStamp[] sdkFiles
    ) {
        this.selection = selection;
        this.assets = assets;
        m_content = content;
        m_sdkFiles = sdkFiles;
    }

    internal string selection { get; }

    internal ScriptPackageAssets assets { get; }

    internal bool IsCurrent(CancellationToken cancellationToken)
    {
        try
        {
            foreach (SdkFileStamp original in m_sdkFiles)
            {
                if (original != SdkFileStamp.Read(new FileInfo(original.path)))
                {
                    return false;
                }
            }
            foreach (FileIdentity original in m_content)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (original != FileIdentity.Read(original.path))
                {
                    return false;
                }
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal byte[] Serialize()
        => JsonSerializer.SerializeToUtf8Bytes(
            new Manifest(selection, assets.compilePaths.ToArray(), assets.runtimePaths.ToArray(), m_content, m_sdkFiles)
        );

    internal void VerifyRetainedAssets(ScriptPackageSnapshot previous)
    {
        Dictionary<string, string> current = m_content.ToDictionary(
            static file => file.path,
            static file => file.fingerprint,
            StringComparer.Ordinal
        );
        HashSet<string> retained = previous.assets.compilePaths.Concat(previous.assets.runtimePaths).ToHashSet(StringComparer.Ordinal);
        foreach (FileIdentity file in previous.m_content)
        {
            if (retained.Contains(file.path) && current.TryGetValue(file.path, out string? fingerprint) && fingerprint != file.fingerprint)
            {
                throw new InvalidDataException(
                    $"SDK restored a script package graph with changed contents at '{file.path}'. Check the package cache and restore configuration."
                );
            }
        }
    }

    internal static ScriptPackageSnapshot Capture(
        string selection,
        DotNetSdkDescriptor sdk,
        string assetsFile,
        ScriptPackageAssets assets,
        CancellationToken cancellationToken
    ) {
        using FileStream stream = File.OpenRead(assetsFile);
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement restore = document.RootElement.GetProperty("project").GetProperty("restore");
        string[] configurations = restore.GetProperty("configFilePaths")
            .EnumerateArray()
            .Select(static value => value.GetString()!)
            .ToArray();
        string sdkDirectory = Path.GetDirectoryName(sdk.cliPath)!;
        SdkFileStamp[] sdkFiles = new DirectoryInfo(sdkDirectory).EnumerateFiles("*.dll")
            .Concat(new DirectoryInfo(Path.Combine(sdkDirectory, "Sdks", "Microsoft.NET.Sdk", "targets")).EnumerateFiles())
            .Select(SdkFileStamp.Read)
            .ToArray();
        FileIdentity[] content = assets.compilePaths.Concat(assets.runtimePaths)
            .Concat(configurations)
            .Distinct(StringComparer.Ordinal)
            .Select(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return FileIdentity.Read(path);
            })
            .ToArray();
        return new ScriptPackageSnapshot(selection, assets, content, sdkFiles);
    }

    internal static string? ReadSelectionKey(
        string dotnetHost,
        string requests,
        IReadOnlyList<ScriptPackageReference> references,
        string runtimeIdentifier
    ) {
        try
        {
            string? sdk = InstalledScriptFramework.ReadSelectionKey(dotnetHost, requests);
            if (sdk is null || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RestoreConfigFile")))
            {
                return null;
            }

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append("script-packages-net10.0-v1");
            Append(sdk);
            Append(runtimeIdentifier);
            foreach (ScriptPackageReference reference in references)
            {
                Append(reference.id.ToUpperInvariant());
                Append(reference.version.ToUpperInvariant());
            }
            foreach (string path in EnumerateConfigurations(requests).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                Append(path);
                using FileStream stream = File.OpenRead(path);
                hash.AppendData(SHA256.HashData(stream));
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());

            void Append(string value)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(value));
                hash.AppendData([0]);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Let the SDK report configuration errors and handle unsupported installations.
            return null;
        }
    }

    internal static ScriptPackageSnapshot? Deserialize(
        string selection,
        Stream payload
    ) {
        Manifest? manifest = JsonSerializer.Deserialize<Manifest>(payload);
        if (manifest is null || manifest.selection != selection || manifest.compile is null || manifest.runtime is null
            || manifest.content is null || manifest.sdk is not { Length: > 0 }
        ) {
            return null;
        }
        var verifiedPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (FileIdentity asset in manifest.content)
        {
            if (string.IsNullOrEmpty(asset.path) || !Path.IsPathFullyQualified(asset.path) || !verifiedPaths.Add(asset.path))
            {
                return null;
            }
        }
        if (!manifest.compile.Concat(manifest.runtime).All(verifiedPaths.Contains)
            || !manifest.sdk.All(static file => !string.IsNullOrEmpty(file.path) && Path.IsPathFullyQualified(file.path))
        ) {
            return null;
        }
        return new ScriptPackageSnapshot(
            selection,
            new ScriptPackageAssets(manifest.compile, manifest.runtime),
            manifest.content,
            manifest.sdk
        );
    }

    private static IEnumerable<string> EnumerateConfigurations(string requests)
    {
        for (var directory = new DirectoryInfo(requests); directory is not null; directory = directory.Parent)
        {
            foreach (string path in ReadConfigurations(directory.FullName, "nuget.config", "packages.lock.json"))
            {
                yield return path;
            }
        }
        string[] userRoots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "NuGet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "NuGet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet"),
            Path.Combine(Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") ?? string.Empty, ".nuget", "NuGet")
        ];
        foreach (string root in userRoots.Where(Path.IsPathFullyQualified))
        {
            foreach (string path in ReadConfigurations(root, "nuget.config").Concat(ReadConfigurations(Path.Combine(root, "config"))))
            {
                yield return path;
            }
        }
        string[] machineRoots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "NuGet", "Config"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NuGet", "Config"),
            Path.Combine(Environment.GetEnvironmentVariable("NUGET_COMMON_APPLICATION_DATA") ?? string.Empty, "NuGet", "Config"),
            "/etc/opt/NuGet/Config"
        ];
        foreach (string root in machineRoots.Where(Path.IsPathFullyQualified))
        {
            foreach (string path in ReadConfigurations(root))
            {
                yield return path;
            }
        }

        static IEnumerable<string> ReadConfigurations(
            string directory,
            params string[] fileNames
        ) => Directory.Exists(directory)
             ? Directory.EnumerateFiles(directory).Where(path => (
                 fileNames.Length == 0
                 ? Path.GetExtension(path).Equals(".config", StringComparison.OrdinalIgnoreCase)
                 : fileNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
             ))
             : [];
    }

    private sealed record Manifest(
        string selection,
        string[] compile,
        string[] runtime,
        FileIdentity[] content,
        SdkFileStamp[] sdk
    );

    private readonly record struct SdkFileStamp(
        string path,
        long length,
        DateTime modified,
        DateTime created
    ) {
        internal static SdkFileStamp Read(FileInfo file)
            => new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
    }

    private readonly record struct FileIdentity(
        string path,
        string fingerprint
    ) {
        internal static FileIdentity Read(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return new FileIdentity(path, Convert.ToHexStringLower(SHA256.HashData(stream)));
        }
    }
}
