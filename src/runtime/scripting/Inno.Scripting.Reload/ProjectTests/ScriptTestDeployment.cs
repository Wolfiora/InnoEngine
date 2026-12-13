using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Inno.Extensibility.Modules;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Projects the published compiler artifacts into the test worker's private protocol.
/// </summary>
/// <param name="generation">
/// Catalog token for this test run.
/// </param>
/// <param name="compilation">
/// Leased compiler output to activate.
/// </param>
public sealed class ScriptTestDeployment(
    Guid generation,
    ScriptCompilationResult compilation
) {
    /// <summary>
    /// Captures the complete module and fingerprint set.
    /// </summary>
    /// <returns>
    /// The encoded deployment descriptor.
    /// </returns>
    public byte[] Encode()
    {
        var deployment = new ProjectTestDeployment(
            generation,
            compilation.outputDirectory ?? throw new InvalidOperationException("Missing test artifacts."),
            compilation.artifactFingerprints,
            compilation.moduleDeployments.Select(module => new ScriptExecutionModule(
                module.moduleName,
                Path.GetFileName(module.mainAssemblyPath),
                module.domain == AssemblyDomain.InnoPlugin,
                module.scope == AssemblyScope.Editor,
                module.preloadAssemblyPaths.Select(static file => Path.GetFileName(file)).ToArray(),
                module.upstreamModuleNames,
                module.assemblyScopes.ToDictionary(static pair => pair.Key, static pair => pair.Value == AssemblyScope.Editor),
                module.managedDependencyNames
            )).ToArray()
        );
        return JsonSerializer.SerializeToUtf8Bytes(deployment);
    }
}
