using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Supplies the host-selected framework contract for one compilation or IDE projection operation.
/// </summary>
public interface IScriptCompilationEnvironmentProvider
{
    /// <summary>
    /// Captures current SDK inputs without choosing a framework inside the scripting compiler.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels input preparation before any script artifact is published.
    /// </param>
    /// <returns>
    /// Complete immutable inputs; missing or inconsistent SDK inputs must fail explicitly.
    /// </returns>
    ScriptCompilationInputs Capture(CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores script package declarations and returns the managed assets selected by the SDK.
    /// </summary>
    /// <param name="references">
    /// The exact package requirements for one script assembly and its upstream assemblies.
    /// </param>
    /// <param name="runtimeIdentifier">
    /// The runtime identifier selected for the active Editor or Player.
    /// </param>
    /// <param name="refresh">
    /// Runs a fresh SDK restore for a deployment, including the SDK's restore diagnostics and audit policy.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels restore and evaluation.
    /// </param>
    /// <returns>
    /// The frozen images of the managed assets selected by the SDK.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// The provider does not supply SDK package restore.
    /// </exception>
    ValueTask<ScriptPackageAssets> RestorePackagesAsync(
        IReadOnlyList<ScriptPackageReference> references,
        string runtimeIdentifier,
        bool refresh = false,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException("The selected script compilation environment does not support NuGet packages.");
}
