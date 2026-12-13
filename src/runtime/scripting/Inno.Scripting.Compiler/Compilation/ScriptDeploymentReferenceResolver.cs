using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Inno.Core.Serialization.Generators;
using Inno.Runtime.Generators;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptDeploymentReferenceResolver
{
    private const string GENERATOR_CONTRACT = "Inno.ScriptingGeneratorContract";

    private static readonly Assembly[] GENERATORS =
    [
        typeof(RuntimeModuleCatalogGenerator).Assembly,
        typeof(SerializationConverterGenerator).Assembly
    ];

    internal IReadOnlyDictionary<string, string> Capture(
        ScriptRuntimeDeploymentInputs inputs,
        CancellationToken cancellationToken
    ) {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        IEnumerable<string> generators = GENERATORS.Select(generator => (
            Path.Combine(inputs.generatorDirectory, generator.GetName().Name + ".dll")
        ));
        long bytes = 0;
        foreach (string path in EnumerateRuntime(inputs).Concat(generators).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream stream = File.OpenRead(path);
            bytes += stream.Length;
            if (bytes > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("The Player runtime exceeds the metadata budget.");
            }
            files.Add(path, Convert.ToHexString(SHA256.HashData(stream)));
        }
        return files;
    }

    internal ScriptDeploymentReferenceSet Resolve(
        ScriptRuntimeDeploymentInputs inputs,
        IReadOnlyDictionary<string, string> selection,
        CancellationToken cancellationToken
    ) {
        string[] paths = EnumerateRuntime(inputs);
        var selectedPaths = new HashSet<string>(paths, StringComparer.Ordinal);
        foreach (Assembly generator in GENERATORS)
        {
            selectedPaths.Add(Path.Combine(inputs.generatorDirectory, generator.GetName().Name + ".dll"));
        }
        if (!selectedPaths.SetEquals(selection.Keys))
        {
            throw new InvalidDataException("The selected Player runtime file list changed after capture.");
        }
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<MetadataReference> references = [];
        using IncrementalHash fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(fingerprint, "Inno.ScriptDeploymentReferences");
        Append(fingerprint, inputs.runtimeIdentifier ?? System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
        var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bytes += new FileInfo(path).Length;
            if (bytes > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("The Player runtime exceeds the metadata budget.");
            }
            ImmutableArray<byte> image = ImmutableArray.Create(File.ReadAllBytes(path));
            string simpleName;
            try
            {
                using var reader = new PEReader(image);
                MetadataReader metadata = ReadMetadata(reader, path);
                simpleName = metadata.GetString(metadata.GetAssemblyDefinition().Name);
                if (!simpleName.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Target Player file '{path}' contains assembly '{simpleName}'.");
                }
                foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
                {
                    string dependency = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                    if (dependency.StartsWith("Inno.", StringComparison.OrdinalIgnoreCase))
                    {
                        dependencies.TryAdd(dependency, simpleName);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or BadImageFormatException)
            {
                throw new InvalidDataException(
                    $"Target Player runtime assembly '{Path.GetFileName(path)}' is not valid managed metadata.",
                    exception
                );
            }

            if (!identities.Add(simpleName))
            {
                throw new InvalidDataException(
                    $"The target Player runtime contains more than one '{simpleName}' assembly identity."
                );
            }

            Append(fingerprint, Path.GetFileName(path));
            VerifyImage(selection, fingerprint, path, image);
            references.Add(MetadataReference.CreateFromImage(image, filePath: path));
        }

        foreach (Assembly generator in GENERATORS)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = generator.GetName().Name!;
            string path = Path.Combine(inputs.generatorDirectory, name + ".dll");
            string? expected = generator.GetCustomAttributes<AssemblyMetadataAttribute>()
                .SingleOrDefault(static attribute => attribute.Key == GENERATOR_CONTRACT)?.Value;
            bytes += new FileInfo(path).Length;
            if (bytes > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("The Player runtime exceeds the metadata budget.");
            }
            ImmutableArray<byte> image = ImmutableArray.Create(File.ReadAllBytes(path));
            using var reader = new PEReader(image);
            MetadataReader metadata = ReadMetadata(reader, path);
            string actualName = metadata.GetString(metadata.GetAssemblyDefinition().Name);
            string? actual = ReadGeneratorContract(metadata);
            if (string.IsNullOrEmpty(expected) || !string.Equals(name, actualName, StringComparison.Ordinal)
                || !string.Equals(expected, actual, StringComparison.Ordinal)
            ) {
                throw new InvalidDataException(
                    $"Selected Player generator '{path}' does not match the compiler inputs. "
                    + $"Expected '{name}' contract '{expected ?? "<missing>"}', found '{actualName}' contract '{actual ?? "<missing>"}'. "
                    + "Prepare the Player Support Pack from the same generator sources and SDK inputs."
                );
            }
            Append(fingerprint, name);
            VerifyImage(selection, fingerprint, path, image);
        }

        return new ScriptDeploymentReferenceSet(
            references,
            Convert.ToHexString(fingerprint.GetHashAndReset()),
            dependencies.Where(pair => !identities.Contains(pair.Key)).ToDictionary()
        );
    }

    private static string[] EnumerateRuntime(ScriptRuntimeDeploymentInputs inputs)
    {
        string normalizedDirectory = inputs.referenceDirectory;
        if (!Directory.Exists(normalizedDirectory))
        {
            throw new DirectoryNotFoundException(
                $"The target Player runtime directory '{normalizedDirectory}' does not exist."
            );
        }

        string[] paths = Directory
            .EnumerateFiles(normalizedDirectory, "Inno.*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            throw new InvalidDataException(
                $"The target Player runtime directory '{normalizedDirectory}' contains no Inno runtime assemblies."
            );
        }

        if (paths.Length > 2048)
        {
            throw new InvalidDataException("The Player runtime exceeds the reference count budget.");
        }
        return paths;
    }

    private static void VerifyImage(
        IReadOnlyDictionary<string, string> selection,
        IncrementalHash fingerprint,
        string path,
        ImmutableArray<byte> image
    ) {
        byte[] digest = SHA256.HashData(image.AsSpan());
        if (selection[path] != Convert.ToHexString(digest))
        {
            throw new InvalidDataException($"Selected Player file '{path}' changed after capture.");
        }
        fingerprint.AppendData(digest);
    }

    private static MetadataReader ReadMetadata(
        PEReader reader,
        string path
    ) {
        if (!reader.HasMetadata)
        {
            throw new InvalidDataException($"Selected Player input '{path}' has no managed metadata.");
        }
        MetadataReader metadata = reader.GetMetadataReader();
        if (!metadata.IsAssembly)
        {
            throw new InvalidDataException($"Selected Player input '{path}' is not an assembly.");
        }
        return metadata;
    }

    private static string? ReadGeneratorContract(MetadataReader metadata)
    {
        string? contract = null;
        foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
            {
                continue;
            }
            MemberReference constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }
            TypeReference type = metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (metadata.GetString(type.Namespace) != "System.Reflection"
                || metadata.GetString(type.Name) != nameof(AssemblyMetadataAttribute)
            ) {
                continue;
            }
            BlobReader value = metadata.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() != GENERATOR_CONTRACT)
            {
                continue;
            }
            if (contract is not null)
            {
                throw new InvalidDataException("A selected Player generator declares duplicate input contracts.");
            }
            contract = value.ReadSerializedString();
        }
        return contract;
    }

    private static void Append(
        IncrementalHash hash,
        string value
    ) {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }
}

internal sealed record ScriptDeploymentReferenceSet(
    IReadOnlyList<MetadataReference> references,
    string fingerprint,
    IReadOnlyDictionary<string, string> missingDependencies
);
