using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Bindings;

/// <summary>
/// Stages all selected targets before changing any checked-in binding directory.
/// </summary>
public sealed class BindingSourcePublication : IDisposable
{
    private readonly Dictionary<string, Dictionary<string, string>> m_start = new(StringComparer.Ordinal);
    private readonly List<Entry> m_entries = [];
    private readonly List<string> m_changes = [];
    private readonly string m_owner;
    private readonly ProcessOwnedDirectory m_stage;
    private bool m_recovery;

    /// <summary>
    /// Claims a private candidate workspace in the source checkout.
    /// </summary>
    /// <param name="root">
    /// Absolute engine root.
    /// </param>
    public BindingSourcePublication(string root)
    {
        m_owner = Path.Combine(root, "artifacts", "build-tools", "bindings");
        m_stage = ProcessOwnedDirectory.CreateAsync(m_owner).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Gets the added, removed and modified files in the requested sets.
    /// </summary>
    public IReadOnlyList<string> changes => m_changes.AsReadOnly();

    /// <summary>
    /// Releases uncommitted candidates unless recovery requires the previous directories.
    /// </summary>
    public void Dispose()
    {
        if (!m_recovery)
        {
            m_stage.Dispose();
        }
    }

    /// <summary>
    /// Captures the destination inventory before any external generation work.
    /// </summary>
    /// <param name="context">
    /// The source checkout.
    /// </param>
    /// <param name="request">
    /// The complete set requested for one target.
    /// </param>
    public void Capture(
        NativeBuildContext context,
        NativeBindingGenerationRequest request
    ) {
        foreach (NativeComponentDescriptor component in request.components)
        {
            string path = Path.Combine(component.GetNativeRoot(context.engineRoot), "Generated", request.targetID);
            m_start.Add(path, Inventory(path));
        }
    }

    /// <summary>
    /// Converts one verified generation into a portable set without touching its destination.
    /// </summary>
    /// <param name="context">
    /// The source and compiler selection used for generation.
    /// </param>
    /// <param name="catalog">
    /// Registered binding owner.
    /// </param>
    /// <param name="component">
    /// Selected native project.
    /// </param>
    /// <param name="options">
    /// Product linkage and include paths.
    /// </param>
    /// <param name="result">
    /// Borrowed immutable generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels staging.
    /// </param>
    public void Stage(
        NativeBuildContext context,
        NativeBindingCatalog catalog,
        NativeComponentDescriptor component,
        NativeComponentBuildOptions options,
        NativeBindingGenerationDescriptor result,
        CancellationToken cancellationToken
    ) {
        string key = component.id + "/" + catalog.targetID;
        string destination = Path.Combine(component.GetNativeRoot(context.engineRoot), "Generated", catalog.targetID);
        string candidate = Path.Combine(m_stage.directory, "next", key);
        string backup = Path.Combine(m_stage.directory, "previous", key);
        string native = Path.Combine(candidate, "Native");
        string managed = Path.Combine(candidate, "Managed");
        Directory.CreateDirectory(managed);
        Directory.CreateDirectory(native);
        WriteSource(result.bindingsPath, Path.Combine(managed, "Bindings.cs"));
        NativeBindingCompilation compilation = NativeBindingCompilation.Load(result.nativeDirectory);
        string prefix = catalog.abi + "/native/";
        for (int index = 0; index < compilation.files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeBindingSourceFile input = compilation.files[index];
            if (input.rootId != "generated")
            {
                continue;
            }
            if (!input.relativePath.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException("Foreign native output: " + input.relativePath);
            }
            string relative = input.relativePath[prefix.Length..];
            string path = Path.Combine(native, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] content = WriteSource(Path.Combine(result.nativeDirectory, input.relativePath), path, input);
            compilation.files[index] = input with
            {
                relativePath = relative,
                length = content.Length,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(content))
            };
        }
        // The toolchain fingerprints its own SDK. Its private header graph belongs to this
        // generation only. Publishing it would require the exact same SDK on every builder.
        HashSet<string> frozen = compilation.roots.Where(static root => root.frozen)
            .Select(static root => root.id)
            .ToHashSet(StringComparer.Ordinal);
        if (compilation.files.Any(input => input.compile && !frozen.Contains(input.rootId)))
        {
            throw new InvalidDataException("A binding cannot publish SDK translation units.");
        }
        NativeBindingIncludeDirectory[] includes = compilation.includeDirectories
            .Where(include => frozen.Contains(include.rootId) || !include.system || include.framework)
            .ToArray();
        NativeBindingCompilation portable = compilation with
        {
            roots = compilation.roots.Where(root => root.frozen || includes.Any(include => include.rootId == root.id)).ToArray(),
            files = compilation.files.Where(input => frozen.Contains(input.rootId)).ToArray(),
            includeDirectories = includes
        };
        portable.WritePortable(context.engineRoot, Path.Combine(native, "compilation.json"));
        catalog.WriteManifest(context, component, options, candidate, cancellationToken);
        Dictionary<string, string> before = m_start[destination];
        VerifyUnchanged(destination, before);
        Dictionary<string, string> after = Inventory(candidate);
        if (before.Keys.Except(after.Keys).Any())
        {
            string receipt = Path.Combine(destination, "binding.json");
            using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(receipt));
            foreach (string path in before.Keys.Except(after.Keys))
            {
                if (!metadata.RootElement.GetProperty("outputs").TryGetProperty(path, out JsonElement expected)
                    || expected.GetString() != before[path]
                ) {
                    throw new InvalidDataException($"Refusing to remove unowned or changed file {destination}/{path}.");
                }
            }
        }
        int count = m_changes.Count;
        foreach (string path in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            if (before.GetValueOrDefault(path) != after.GetValueOrDefault(path))
            {
                string action = !before.ContainsKey(path) ? "added" : !after.ContainsKey(path) ? "removed" : "changed";
                string details = action == "changed" && path == "binding.json"
                                 ? DescribeChanges(Path.Combine(destination, path), Path.Combine(candidate, path))
                                 : string.Empty;
                m_changes.Add($"{action} {key}/{path}{details}");
            }
        }
        if (count != m_changes.Count)
        {
            m_entries.Add(new Entry(destination, candidate, backup, before, context, catalog, component, options));
        }
    }

    /// <summary>
    /// Publishes changed directories under a shared lock and rolls back a failed batch.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels waiting or validation before installation.
    /// </param>
    /// <returns>
    /// Completion after publication or rollback.
    /// </returns>
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        using FileLease lease = await FileLease.AcquireAsync(
            Path.Combine(m_owner, "publication.lock"),
            Timeout.InfiniteTimeSpan,
            cancellationToken
        ).ConfigureAwait(false);
        string journal = Path.Combine(m_owner, "pending.json");
        if (File.Exists(journal))
        {
            throw new InvalidDataException("Unfinished binding publication requires recovery from " + journal);
        }
        if (m_entries.Count == 0)
        {
            return;
        }
        foreach (Entry entry in m_entries)
        {
            VerifyUnchanged(entry.destination, entry.before);
            string receipt = Path.Combine(entry.candidate, "binding.json");
            byte[] initial = File.ReadAllBytes(receipt);
            entry.catalog.WriteManifest(
                new NativeBuildContext(entry.context.engineRoot, entry.context.configuration),
                entry.component,
                entry.options,
                entry.candidate,
                cancellationToken
            );
            if (!initial.AsSpan().SequenceEqual(File.ReadAllBytes(receipt)))
            {
                throw new IOException("Inputs changed while staging " + entry.destination);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        new AtomicFile().WriteAllBytes(
            journal,
            JsonSerializer.SerializeToUtf8Bytes(m_entries.Select(static item => new { item.destination, item.candidate, item.backup }))
        );
        try
        {
            foreach (Entry entry in m_entries)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(entry.destination)!);
                Directory.CreateDirectory(Path.GetDirectoryName(entry.backup)!);
                if (Directory.Exists(entry.destination))
                {
                    Directory.Move(entry.destination, entry.backup);
                }
                Directory.Move(entry.candidate, entry.destination);
            }
            File.Delete(journal);
        }
        catch (Exception failure)
        {
            try
            {
                foreach (Entry entry in m_entries.AsEnumerable().Reverse())
                {
                    if (!Directory.Exists(entry.candidate))
                    {
                        Directory.Move(entry.destination, entry.candidate);
                    }
                    if (Directory.Exists(entry.backup))
                    {
                        Directory.Move(entry.backup, entry.destination);
                    }
                }
                File.Delete(journal);
            }
            catch (Exception rollback)
            {
                m_recovery = true;
                throw new AggregateException("Incomplete rollback. See " + journal, failure, rollback);
            }
            throw;
        }
    }

    private static byte[] WriteSource(
        string source,
        string destination,
        NativeBindingSourceFile? input = null
    ) {
        byte[] bytes = File.ReadAllBytes(source);
        if (input is not null && (input.length != bytes.Length || input.sha256 != Convert.ToHexStringLower(SHA256.HashData(bytes))))
        {
            throw new InvalidDataException("Binding output changed before publication: " + source);
        }
        if (bytes.AsSpan().Contains((byte)'\r'))
        {
            int count = 0;
            for (int index = 0; index < bytes.Length; index++)
            {
                if (bytes[index] != '\r' || index + 1 == bytes.Length || bytes[index + 1] != '\n')
                {
                    bytes[count++] = bytes[index];
                }
            }
            bytes = bytes[..count];
        }
        File.WriteAllBytes(destination, bytes);
        return bytes;
    }

    private static string DescribeChanges(
        string current,
        string candidate
    ) {
        using JsonDocument next = JsonDocument.Parse(File.ReadAllBytes(candidate));
        try
        {
            using JsonDocument previous = JsonDocument.Parse(File.ReadAllBytes(current));
            if (previous.RootElement.ValueKind != JsonValueKind.Object)
            {
                return " (invalid receipt)";
            }
            List<string> reasons = [];
            foreach (JsonProperty field in next.RootElement.EnumerateObject())
            {
                if (field.NameEquals("outputs"))
                {
                    continue;
                }
                if (!previous.RootElement.TryGetProperty(field.Name, out JsonElement value))
                {
                    reasons.Add($"missing {field.Name}");
                }
                else if (!JsonElement.DeepEquals(value, field.Value))
                {
                    reasons.Add($"{field.Name} {value.GetRawText()} -> {field.Value.GetRawText()}");
                }
            }
            return reasons.Count == 0 ? string.Empty : $" ({string.Join(", ", reasons)})";
        }
        catch (JsonException)
        {
            return " (invalid receipt)";
        }
    }

    private static void VerifyUnchanged(
        string path,
        Dictionary<string, string> before
    ) {
        Dictionary<string, string> current = Inventory(path);
        if (current.Count != before.Count || before.Any(pair => current.GetValueOrDefault(pair.Key) != pair.Value))
        {
            throw new IOException("Concurrent binding edit: " + path);
        }
    }

    private static Dictionary<string, string> Inventory(string directory)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(directory))
        {
            RejectLink(directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
            {
                RejectLink(path);
                if (Directory.Exists(path))
                {
                    continue;
                }
                using FileStream input = File.OpenRead(path);
                result.Add(Path.GetRelativePath(directory, path).Replace('\\', '/'), Convert.ToHexStringLower(SHA256.HashData(input)));
            }
        }
        return result;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Linked binding destination: " + path);
        }
    }

    private sealed record Entry(
        string destination,
        string candidate,
        string backup,
        Dictionary<string, string> before,
        NativeBuildContext context,
        NativeBindingCatalog catalog,
        NativeComponentDescriptor component,
        NativeComponentBuildOptions options
    );
}
