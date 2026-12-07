using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Contains the managed compile-time and runtime paths selected by the host SDK for a package graph.
/// </summary>
public sealed class ScriptPackageAssets
{
    /// <summary>
    /// Captures both sets of SDK-selected managed assembly paths.
    /// </summary>
    /// <param name="compilePaths">
    /// Paths used as compilation references.
    /// </param>
    /// <param name="runtimePaths">
    /// Implementation paths selected for deployment.
    /// </param>
    public ScriptPackageAssets(
        IEnumerable<string> compilePaths,
        IEnumerable<string> runtimePaths
    ) {
        ArgumentNullException.ThrowIfNull(compilePaths);
        ArgumentNullException.ThrowIfNull(runtimePaths);
        this.compilePaths = Array.AsReadOnly(compilePaths.ToArray());
        this.runtimePaths = Array.AsReadOnly(runtimePaths.ToArray());
    }

    /// <summary>
    /// Gets the managed compile-time reference paths.
    /// </summary>
    public IReadOnlyList<string> compilePaths { get; }

    /// <summary>
    /// Gets the managed implementation paths selected for deployment.
    /// </summary>
    public IReadOnlyList<string> runtimePaths { get; }
}
