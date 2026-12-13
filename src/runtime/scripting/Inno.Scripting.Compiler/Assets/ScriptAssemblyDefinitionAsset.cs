using System;
using System.Collections.Generic;
using System.IO;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Defines one project script assembly and its compilation policy.
/// </summary>
[StableTypeID("038c096e-81e9-41dd-a8fb-fd0200ca2acb")]
public sealed class ScriptAssemblyDefinitionAsset : AssetObject
{
    /// <summary>
    /// Creates an empty definition asset for deserialization.
    /// </summary>
    public ScriptAssemblyDefinitionAsset() {}

    /// <summary>
    /// Creates a configured script assembly definition for native asset export.
    /// </summary>
    /// <param name="assemblyName">
    /// Stable managed assembly name.
    /// </param>
    /// <param name="scope">
    /// Runtime or Editor API scope.
    /// </param>
    /// <param name="references">
    /// Referenced script assembly names.
    /// </param>
    /// <param name="defines">
    /// Preprocessor symbols.
    /// </param>
    /// <param name="nullable">
    /// Whether nullable reference analysis is enabled.
    /// </param>
    /// <param name="allowUnsafe">
    /// Whether unsafe source is permitted.
    /// </param>
    /// <param name="managedReferences">
    /// Managed DLL paths relative to the assembly definition's directory.
    /// </param>
    /// <param name="packageReferences">
    /// NuGet package IDs and exact versions written as <c>ID@Version</c>.
    /// </param>
    /// <param name="editorPresentation">
    /// Whether this Editor assembly requires the interactive presentation host.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown for an empty assembly name, an invalid dependency, or a Runtime presentation assembly.
    /// </exception>
    public ScriptAssemblyDefinitionAsset(
        string assemblyName,
        ScriptAssemblyScope scope,
        string[]? references = null,
        string[]? defines = null,
        bool nullable = true,
        bool allowUnsafe = false,
        string[]? managedReferences = null,
        string[]? packageReferences = null,
        bool editorPresentation = false
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        if (editorPresentation && scope != ScriptAssemblyScope.Editor)
        {
            throw new ArgumentException("Presentation assemblies require Editor scope.", nameof(scope));
        }
        this.assemblyName = assemblyName;
        this.scope = scope;
        this.references = references is null ? [] : [.. references];
        this.defines = defines is null ? [] : [.. defines];
        this.nullable = nullable;
        this.allowUnsafe = allowUnsafe;
        this.managedReferences = managedReferences is null ? [] : [.. managedReferences];
        this.packageReferences = packageReferences is null ? [] : [.. packageReferences];
        this.editorPresentation = editorPresentation;
        ValidateManagedReferences();
        _ = GetPackageReferences();
    }

    /// <summary>
    /// Gets the stable assembly name.
    /// </summary>
    [SerializableProperty]
    public string assemblyName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the assembly API scope.
    /// </summary>
    [SerializableProperty]
    public ScriptAssemblyScope scope { get; private set; }

    /// <summary>
    /// Gets referenced script assembly names.
    /// </summary>
    [SerializableProperty]
    public string[] references { get; private set; } = [];

    /// <summary>
    /// Gets preprocessor symbols applied to this assembly.
    /// </summary>
    [SerializableProperty]
    public string[] defines { get; private set; } = [];

    /// <summary>
    /// Gets whether nullable reference analysis is enabled.
    /// </summary>
    [SerializableProperty]
    public bool nullable { get; private set; } = true;

    /// <summary>
    /// Gets whether unsafe source is permitted.
    /// </summary>
    [SerializableProperty]
    public bool allowUnsafe { get; private set; }

    /// <summary>
    /// Gets managed DLL paths relative to the assembly definition's directory.
    /// </summary>
    [SerializableProperty]
    public string[] managedReferences { get; private set; } = [];

    /// <summary>
    /// Gets the NuGet declarations using the <c>ID@Version</c> format.
    /// </summary>
    [SerializableProperty]
    public string[] packageReferences { get; private set; } = [];

    /// <summary>
    /// Gets whether this assembly is compiled only for the interactive Editor presentation host.
    /// </summary>
    [SerializableProperty]
    public bool editorPresentation { get; private set; }

    internal IReadOnlyList<ScriptPackageReference> GetPackageReferences()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new ScriptPackageReference[packageReferences.Length];
        for (int index = 0; index < packageReferences.Length; index++)
        {
            ScriptPackageReference reference = ScriptPackageReference.Parse(packageReferences[index]);
            if (!ids.Add(reference.id))
            {
                throw new ArgumentException($"Package '{reference.id}' is declared more than once.");
            }
            references[index] = reference;
        }
        return references;
    }

    internal void ValidateManagedReferences()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in managedReferences)
        {
            if (string.IsNullOrWhiteSpace(path)
                || !string.Equals(AssetPath.Project(path).localPath, path, StringComparison.Ordinal)
                || !string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase)
                || path.Contains(':')
                || path.Contains("//", StringComparison.Ordinal)
                || !paths.Add(path)
            ) {
                throw new ArgumentException($"Managed reference '{path}' must be a unique relative DLL path.");
            }
        }
    }
}
