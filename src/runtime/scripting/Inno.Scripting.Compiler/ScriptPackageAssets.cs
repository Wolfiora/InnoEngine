using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Contains the managed images selected by the host SDK for a package graph.
/// </summary>
public sealed class ScriptPackageAssets
{
    /// <summary>
    /// Captures both sets of SDK-selected managed assemblies.
    /// </summary>
    /// <param name="compile">
    /// Images used as compilation references.
    /// </param>
    /// <param name="runtime">
    /// Implementation images selected for deployment.
    /// </param>
    public ScriptPackageAssets(
        IEnumerable<ScriptPackageAsset> compile,
        IEnumerable<ScriptPackageAsset> runtime
    ) {
        ArgumentNullException.ThrowIfNull(compile);
        ArgumentNullException.ThrowIfNull(runtime);
        this.compile = Array.AsReadOnly(compile.ToArray());
        this.runtime = Array.AsReadOnly(runtime.ToArray());
    }

    /// <summary>
    /// Gets the frozen compile-time references.
    /// </summary>
    public IReadOnlyList<ScriptPackageAsset> compile { get; }

    /// <summary>
    /// Gets the frozen implementations selected for deployment.
    /// </summary>
    public IReadOnlyList<ScriptPackageAsset> runtime { get; }
}
