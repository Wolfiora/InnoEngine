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

/// <summary>
/// Describes a selected component's native requirements independently of its source generator.
/// </summary>
public sealed record NativeBindingCompilation
{
    private static readonly JsonSerializerOptions OPTIONS = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    private readonly PathBoundary m_paths = new();

    /// <summary>
    /// Gets root bindings whose identities are local to this component.
    /// </summary>
    public required NativeBindingSourceRoot[] roots { get; init; }

    /// <summary>
    /// Gets all exact input files; only files marked compile are translation units.
    /// </summary>
    public required NativeBindingSourceFile[] files { get; init; }

    /// <summary>
    /// Gets include requirements in their original search order.
    /// </summary>
    public required NativeBindingIncludeDirectory[] includeDirectories { get; init; }

    /// <summary>
    /// Gets ordered definitions for manifest translation units; upstream target configuration remains component-owned.
    /// </summary>
    public required string[] defines { get; init; }

    /// <summary>
    /// Gets parser target macro facts; these must not override the consuming compiler's builtins.
    /// </summary>
    public required string[] compilerDefines { get; init; }

    /// <summary>
    /// Gets the minimum C++ standard, or zero when no C++ translation unit is required.
    /// </summary>
    public required int cxxStandard { get; init; }

    /// <summary>
    /// Gets the minimum C standard, or zero when no C translation unit is required.
    /// </summary>
    public required int cStandard { get; init; }

    /// <summary>
    /// Gets the exact native symbols that the component must provide.
    /// </summary>
    public required string[] requiredExports { get; init; }

    /// <summary>
    /// Gets static table entry points, or an empty array for dynamic-only bindings.
    /// </summary>
    public required string[] staticExportSymbols { get; init; }

    /// <summary>
    /// Gets the static table ABI digest, or an empty value when no static table exists.
    /// </summary>
    public required string staticExportAbi { get; init; }

    /// <summary>
    /// Gets static table entries in address-resolution order.
    /// </summary>
    public required string[] staticExportNames { get; init; }

    /// <summary>
    /// Resolves a component-local root using the current checkout and selected output.
    /// </summary>
    /// <param name="engineRoot">
    /// The current checkout's absolute root.
    /// </param>
    /// <param name="nativeDirectory">
    /// The selected generation's absolute native output.
    /// </param>
    /// <param name="rootID">
    /// An ordinal root identity from this description.
    /// </param>
    /// <param name="compiler">
    /// Frozen compiler roots for this target, required for SDK inputs.
    /// </param>
    /// <returns>
    /// The physical root; no other component's root table participates.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The root identity is unknown.
    /// </exception>
    public string ResolveRoot(
        string engineRoot,
        string nativeDirectory,
        string rootID,
        NativeCompilerInputs? compiler = null
    ) {
        NativeBindingSourceRoot root = roots.SingleOrDefault(root => root.id == rootID)
                                       ?? throw new InvalidDataException("Unknown native compilation root: " + rootID);
        if (root.generated)
        {
            return Path.GetFullPath(nativeDirectory);
        }
        if (root.frozen)
        {
            return Path.GetFullPath(root.directory, engineRoot);
        }
        string[] parts = root.directory.Split('/', 2);
        string? physical = parts[0] switch
        {
            "sysroot" => compiler?.sysRoot,
            "include" when parts.Length == 2 && int.TryParse(parts[1], out int index)
                => compiler?.systemIncludeDirectories.ElementAtOrDefault(index),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(physical))
        {
            throw new InvalidDataException("Unresolved target SDK root: " + root.directory);
        }
        return parts[0] == "sysroot" && parts.Length == 2 ? Path.GetFullPath(parts[1], physical) : physical;
    }

    /// <summary>
    /// Stores portable compiler requirements in an owned staging directory.
    /// Repository text uses LF for identity. SDK header contents belong to the local native recipe.
    /// </summary>
    /// <param name="engineRoot">
    /// Checkout containing the declared repository inputs.
    /// </param>
    /// <param name="destination">
    /// Private compilation metadata path to write.
    /// </param>
    public void WritePortable(
        string engineRoot,
        string destination
    ) {
        NativeBindingSourceFile[] selected = files.ToArray();
        for (int index = 0; index < selected.Length; index++)
        {
            NativeBindingSourceFile input = selected[index];
            NativeBindingSourceRoot root = roots.Single(entry => entry.id == input.rootId);
            if (!root.frozen)
            {
                selected[index] = input with { length = null, sha256 = null };
            }
            else if (!root.generated)
            {
                string directory = Path.GetFullPath(root.directory, engineRoot);
                string path = m_paths.Resolve(directory, input.relativePath);
                byte[] content = ReadSource(path, out byte[] original);
                string digest = Convert.ToHexStringLower(SHA256.HashData(content));
                if (input.sha256 != digest && input.sha256 != Convert.ToHexStringLower(original))
                {
                    throw new InvalidDataException("Binding input changed during generation: " + path);
                }
                selected[index] = input with { length = content.Length, sha256 = digest };
            }
        }
        NativeBindingCompilation portable = this with { files = selected };
        portable.Validate();
        File.WriteAllBytes(destination, JsonSerializer.SerializeToUtf8Bytes(portable));
    }

    /// <summary>
    /// Verifies frozen inputs and resolves each locally fingerprinted SDK requirement before use.
    /// </summary>
    /// <param name="resolveRoot">
    /// Resolves a root identity to the selected physical or copied directory.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels verification without publishing a result.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// A required file has a different length or digest.
    /// </exception>
    /// <exception cref="IOException">
    /// A required input is missing or cannot be read.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Verification was canceled.
    /// </exception>
    public void VerifyInputs(
        Func<string, string> resolveRoot,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(resolveRoot);
        foreach (NativeBindingSourceFile input in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = m_paths.Resolve(resolveRoot(input.rootId), input.relativePath);
            using FileStream stream = File.OpenRead(path);
            if (input.sha256 is null || stream.Length == input.length && Convert.ToHexStringLower(SHA256.HashData(stream)) == input.sha256)
            {
                continue;
            }
            NativeBindingSourceRoot root = roots.Single(entry => entry.id == input.rootId);
            if (root.frozen && !root.generated)
            {
                byte[] content = ReadSource(path, out _);
                if (content.Length == input.length && Convert.ToHexStringLower(SHA256.HashData(content)) == input.sha256)
                {
                    continue;
                }
            }
            throw new InvalidDataException("Native compilation input changed: " + path);
        }
    }

    /// <summary>
    /// Enumerates exact file declarations for standalone or aggregate recipe fingerprinting.
    /// </summary>
    /// <param name="engineRoot">
    /// The current checkout's absolute root.
    /// </param>
    /// <param name="nativeDirectory">
    /// The selected native artifact directory.
    /// </param>
    /// <param name="compiler">
    /// Effective target compiler paths for SDK inputs.
    /// </param>
    /// <returns>
    /// All generated, user and SDK inputs with their current physical locations.
    /// </returns>
    public IEnumerable<NativeBuildInput> GetInputs(
        string engineRoot,
        string nativeDirectory,
        NativeCompilerInputs? compiler = null
    ) => files.Select(input => NativeBuildInput.FromPath(
        engineRoot,
        m_paths.Resolve(ResolveRoot(engineRoot, nativeDirectory, input.rootId, compiler), input.relativePath)
    ));

    /// <summary>
    /// Reads the current engine-owned compilation description from a selected native output.
    /// </summary>
    /// <param name="nativeDirectory">
    /// The complete selected generation's native directory.
    /// </param>
    /// <returns>
    /// The validated description; missing or malformed descriptions fail explicitly.
    /// </returns>
    /// <exception cref="IOException">
    /// The description cannot be read.
    /// </exception>
    /// <exception cref="JsonException">
    /// The description does not match the current contract.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A root, path or content identity is invalid.
    /// </exception>
    public static NativeBindingCompilation Load(string nativeDirectory)
    {
        NativeBindingCompilation result = JsonSerializer.Deserialize<NativeBindingCompilation>(
            File.ReadAllBytes(Path.Combine(nativeDirectory, "compilation.json")),
            OPTIONS
        )
                                          ?? throw new InvalidDataException("A native compilation description is required.");
        result.Validate();
        return result;
    }

    internal static byte[] ReadSource(
        string path,
        out byte[] original
    ) {
        byte[] bytes = File.ReadAllBytes(path);
        original = SHA256.HashData(bytes);
        if (bytes.AsSpan().Contains((byte)0) || !bytes.AsSpan().Contains((byte)'\r'))
        {
            return bytes;
        }
        int count = 0;
        for (int index = 0; index < bytes.Length; index++)
        {
            if (bytes[index] != '\r' || index + 1 == bytes.Length || bytes[index + 1] != '\n')
            {
                bytes[count++] = bytes[index];
            }
        }
        return bytes[..count];
    }

    private void Validate()
    {
        if (roots is null
            || files is null
            || includeDirectories is null
            || defines is null
            || compilerDefines is null
            || requiredExports is null
            || staticExportSymbols is null || staticExportNames is null || staticExportAbi is null
        ) {
            throw new InvalidDataException("Native compilation requirements are incomplete.");
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (NativeBindingSourceRoot root in roots)
        {
            if (root is null || string.IsNullOrWhiteSpace(root.id) || !ids.Add(root.id) || root.directory is null
                || root.generated && (!root.frozen || root.directory.Length != 0)
                || !root.generated && !(root.frozen && root.directory == ".") && !IsRelative(root.directory, false)
            ) {
                throw new InvalidDataException($"Invalid or duplicated native compilation root: {root?.id} at {root?.directory}.");
            }
        }
        if (roots.Count(static root => root.generated) != 1)
        {
            throw new InvalidDataException("A native compilation must identify exactly one generated root.");
        }
        var paths = new HashSet<(string, string)>();
        foreach (NativeBindingSourceFile file in files)
        {
            if (file is null || !ids.Contains(file.rootId) || !IsRelative(file.relativePath, false)
                || !paths.Add((file.rootId, file.relativePath)) || !ValidIdentity(file)
            ) {
                throw new InvalidDataException("Native compilation files require unique paths and exact content identities.");
            }
        }
        if (includeDirectories.Any(directory => (
            directory is null || !ids.Contains(directory.rootId)
            || !IsRelative(directory.relativePath, true)
        )) || defines.Any(string.IsNullOrWhiteSpace)
            || compilerDefines.Any(string.IsNullOrWhiteSpace)
            || requiredExports.Any(string.IsNullOrWhiteSpace)
            || staticExportSymbols.Any(string.IsNullOrWhiteSpace)
            || staticExportNames.Any(string.IsNullOrWhiteSpace) || cxxStandard < 0 || cStandard < 0
            || staticExportSymbols.Length == 0 && (staticExportAbi.Length != 0 || staticExportNames.Length != 0)
            || staticExportSymbols.Length != 0 && (staticExportAbi.Length != 64 || staticExportSymbols.Length != 5
            || staticExportAbi.Any(static value => value is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
        ) {
            throw new InvalidDataException("Native compilation search, language or export requirements are invalid.");
        }
    }

    private bool ValidIdentity(NativeBindingSourceFile file)
    {
        if (file.sha256 is null || file.length is null)
        {
            return file.sha256 is null && file.length is null && !file.compile && !roots.Single(root => root.id == file.rootId).frozen;
        }
        return file.length >= 0 && file.sha256.Length == 64
               && file.sha256.All(static value => value is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static bool IsRelative(
        string? value,
        bool allowEmpty
    ) => value is not null && (allowEmpty && value.Length == 0
                               || value.Length > 0 && !Path.IsPathRooted(value) && !value.Contains('\\') && !value.Contains(':')
                                  && value.Split('/').All(static segment => (
                                      segment.Length > 0 && segment is not ("." or "..")
                                      && segment.AsSpan().IndexOfAnyInRange('\0', '\x1f') < 0
                                  )));
}
