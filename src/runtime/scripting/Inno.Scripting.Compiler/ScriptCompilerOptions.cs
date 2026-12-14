using System;
using System.IO;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Identifies the project and derived-cache locations used by one script compiler.
/// </summary>
public sealed class ScriptCompilerOptions
{
    /// <summary>
    /// Gets the project root containing Assets and Library.
    /// </summary>
    public required string projectRootDirectory { get; init; }

    /// <summary>
    /// Gets the host-owned source of SDK framework inputs for each operation.
    /// </summary>
    public required IScriptCompilationEnvironmentProvider compilationEnvironment { get; init; }

    /// <summary>
    /// Gets the optional interactive host compiler for explicitly marked Editor presentation assemblies.
    /// </summary>
    public IScriptPresentationCompiler? presentationCompiler { get; init; }

    /// <summary>
    /// Gets the SDK host for a resident Compiler launched through the Editor executable.
    /// Headless build owners omit this to compile in their own workspace.
    /// </summary>
    public string? workerHost { get; init; }

    /// <summary>
    /// Gets the managed role entry assembly for applications whose worker composition differs from their executable.
    /// </summary>
    public string? workerEntryAssembly { get; init; }

    /// <summary>
    /// Gets the host scope that marks live project workers as retained during SDK input capture.
    /// </summary>
    public Func<IDisposable>? retainWorkersForSdkAdmission { get; init; }

    internal string ideDirectory => Path.Combine(projectRootDirectory, "Library", "IDE");

    internal string outputDirectory => Path.Combine(projectRootDirectory, "Library", "Artifacts", "ScriptAssemblies");

    internal string scriptApiDirectory => Path.Combine(projectRootDirectory, "Library", "ScriptApi");
}
