using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Describes the complete binding generation selected by one native build request.
/// </summary>
public sealed class NativeBindingGenerationDescriptor
{
    private readonly BuildCachePaths m_cachePaths = new();

    /// <summary>
    /// Gets the immutable input identity assigned to this target generation.
    /// </summary>
    public required string fingerprint { get; init; }

    /// <summary>
    /// Gets whether the generated context uses runtime-resolved imports instead of a module provider.
    /// This initialization choice is independent of static or shared native linkage.
    /// </summary>
    public required bool usesRuntimeImports { get; init; }

    /// <summary>
    /// Gets the absolute managed source path selected by the component project.
    /// </summary>
    public required string bindingsPath { get; init; }

    /// <summary>
    /// Gets the complete native artifact and compilation-requirement directory, or empty when none is required.
    /// </summary>
    public required string nativeDirectory { get; init; }

    /// <summary>
    /// Gets the immutable artifact root protected by reading leases, or an empty value for mutable host sources.
    /// </summary>
    public required string artifactDirectory { get; init; }

    /// <summary>
    /// Gets the publisher root coordinating immutable artifact readers and retirement, or empty for host sources.
    /// This owner remains unchanged when component sources are copied into a frozen build workspace.
    /// </summary>
    public required string artifactOwnerDirectory { get; init; }

    /// <summary>
    /// Atomically writes this completed generation to a request-owned descriptor file.
    /// </summary>
    /// <param name="path">
    /// The descriptor destination; a unique path keeps concurrent requests independent.
    /// </param>
    public void Write(string path)
    {
        string destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(this));
            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    internal void Validate()
    {
        NativeBindingGenerationDescriptor descriptor = this;
        if (string.IsNullOrWhiteSpace(descriptor.fingerprint)
            || string.IsNullOrWhiteSpace(descriptor.bindingsPath) || !Path.IsPathFullyQualified(descriptor.bindingsPath)
            || !File.Exists(descriptor.bindingsPath) || descriptor.nativeDirectory is null || descriptor.artifactDirectory is null
            || descriptor.artifactOwnerDirectory is null
            || descriptor.artifactDirectory.Length == 0 && descriptor.artifactOwnerDirectory.Length != 0
            || descriptor.artifactDirectory.Length > 0 && !Path.IsPathFullyQualified(descriptor.artifactOwnerDirectory)
            || descriptor.artifactDirectory.Length > 0 && (!Path.IsPathFullyQualified(descriptor.artifactDirectory)
                                                           || Path.GetFullPath(descriptor.bindingsPath) != Path.Combine(
                                                               Path.GetFullPath(descriptor.artifactDirectory),
                                                               "Generated",
                                                               "Bindings.cs"
                                                           ))
            || descriptor.nativeDirectory.Length > 0 && (!Path.IsPathFullyQualified(descriptor.nativeDirectory)
                                                         || !Directory.Exists(descriptor.nativeDirectory))
        ) {
            throw new InvalidDataException("The binding generation descriptor does not identify complete outputs.");
        }
        if (descriptor.artifactDirectory.Length > 0)
        {
            m_cachePaths.RequireChild(descriptor.artifactOwnerDirectory, descriptor.artifactDirectory);
        }
    }

    /// <summary>
    /// Persists and validates binding generation selections.
    /// </summary>
    public sealed class Store
    {
        private readonly AtomicFile m_atomicFile = new();

        /// <summary>
        /// Writes the exact native binding identities for a subsequent managed build without reselecting generations.
        /// Identical content preserves the existing import timestamp; changed content is installed atomically.
        /// </summary>
        /// <param name="path">
        /// The MSBuild selection document in an intermediate directory exclusively owned by the caller.
        /// </param>
        /// <param name="generations">
        /// Explicit checkout-relative native project paths and their complete selected generations.
        /// </param>
        /// <param name="linkage">
        /// Explicit linkage of each selected component, used by its managed native initialization boundary.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A project name is unsafe or repeated, or component linkage is invalid or incomplete.
        /// </exception>
        /// <exception cref="ArgumentNullException">
        /// The generation or linkage closure is null.
        /// </exception>
        /// <exception cref="IOException">
        /// The selection cannot be read or its complete replacement cannot be installed.
        /// </exception>
        public void WriteSelection(
            string path,
            IReadOnlyDictionary<string, NativeBindingGenerationDescriptor> generations,
            IReadOnlyDictionary<string, NativeLibraryKind> linkage
        ) {
            XDocument document = CreateSelection(generations, linkage);
            string destination = Path.GetFullPath(path);
            using var buffer = new MemoryStream();
            document.Save(buffer);
            byte[] content = buffer.ToArray();
            if (File.Exists(destination) && File.ReadAllBytes(destination).AsSpan().SequenceEqual(content))
            {
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            m_atomicFile.WriteAllBytes(destination, content);
        }

        /// <summary>
        /// Rejects publication when the managed selection differs from the complete native generations to deploy.
        /// </summary>
        /// <param name="path">
        /// The operation-owned selection consumed during managed compilation.
        /// </param>
        /// <param name="generations">
        /// The complete current native project closure and its selected generations.
        /// </param>
        /// <param name="linkage">
        /// The exact component linkage used to build the native closure.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// The selection differs in project closure, fingerprint, source location, linkage, or structure.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// The current generation closure has an unsafe or repeated project name.
        /// </exception>
        /// <exception cref="ArgumentNullException">
        /// The current generation closure is null.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// The managed selection is no longer available.
        /// </exception>
        /// <exception cref="System.Xml.XmlException">
        /// The selection is not a valid XML document.
        /// </exception>
        public void ValidateSelection(
            string path,
            IReadOnlyDictionary<string, NativeBindingGenerationDescriptor> generations,
            IReadOnlyDictionary<string, NativeLibraryKind> linkage
        ) {
            if (!XNode.DeepEquals(XDocument.Load(path), CreateSelection(generations, linkage)))
            {
                throw new InvalidDataException("Native publication must preserve the exact binding selection used by managed compilation.");
            }
        }

        /// <summary>
        /// Reads and validates the result of a completed component generation request.
        /// </summary>
        /// <param name="path">
        /// The request-owned descriptor file written after successful generation.
        /// </param>
        /// <returns>
        /// The selected generation whose managed source and optional bridge are present.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// The descriptor is missing required output identities or contains unavailable outputs.
        /// </exception>
        /// <exception cref="JsonException">
        /// The descriptor cannot be read as the current contract.
        /// </exception>
        /// <exception cref="IOException">
        /// An immutable artifact escapes its declared publisher or traverses a linked directory.
        /// </exception>
        public NativeBindingGenerationDescriptor Load(string path)
        {
            NativeBindingGenerationDescriptor descriptor = JsonSerializer.Deserialize<NativeBindingGenerationDescriptor>(
                File.ReadAllText(path)
            ) ?? throw new InvalidDataException("The binding generation descriptor is empty.");
            descriptor.Validate();
            return descriptor;
        }

        private XDocument CreateSelection(
            IReadOnlyDictionary<string, NativeBindingGenerationDescriptor> generations,
            IReadOnlyDictionary<string, NativeLibraryKind> linkage
        ) {
            ArgumentNullException.ThrowIfNull(generations);
            ArgumentNullException.ThrowIfNull(linkage);
            if (generations.Count != linkage.Count || generations.Keys.Any(key => !linkage.ContainsKey(key)))
            {
                throw new ArgumentException("Binding selections require exact component linkage coverage.", nameof(linkage));
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var document = new XElement("Project");
            foreach (KeyValuePair<string, NativeBindingGenerationDescriptor> entry in generations.OrderBy(
                static entry => entry.Key,
                StringComparer.Ordinal
            )) {
                string name = Path.GetFileNameWithoutExtension(entry.Key);
                if (string.IsNullOrWhiteSpace(name) || name.Any(static value => (
                    !char.IsAsciiLetterOrDigit(value)
                    && value is not ('.' or '_' or '-')
                )) || !names.Add(name)
                ) {
                    throw new ArgumentException("Binding selections require unique portable project names.", nameof(generations));
                }
                if (!Enum.IsDefined(linkage[entry.Key]))
                {
                    throw new ArgumentException("A selected native component requires supported linkage.", nameof(linkage));
                }
                document.Add(
                    new XElement(
                        "PropertyGroup",
                        new XAttribute("Condition", "'$(MSBuildProjectName)' == '" + name + "'"),
                        new XElement("BindGenExpectedFingerprint", entry.Value.fingerprint),
                        new XElement("BindGenArtifactDirectory", entry.Value.artifactDirectory),
                        new XElement("BindGenArtifactOwnerDirectory", entry.Value.artifactOwnerDirectory),
                        new XElement("InnoNativeLibraryKind", linkage[entry.Key]),
                        new XElement("InnoNativeRuntimeImports", entry.Value.usesRuntimeImports ? "true" : "false"),
                        new XElement("BindGenOutputDirectory", Path.GetDirectoryName(entry.Value.bindingsPath))
                    )
                );
            }
            return new XDocument(document);
        }
    }
}
