namespace Inno.Scripting.Compiler;

/// <summary>
/// Identifies the capability granted to a private scripting connection.
/// </summary>
public enum ScriptWorkerRole
{
    /// <summary>
    /// Builds script assemblies and their IDE projection.
    /// </summary>
    Compiler = 1,
    /// <summary>
    /// Stages and runs authoring modules.
    /// </summary>
    Authoring = 2,
    /// <summary>
    /// Discovers and runs project tests in a private compilation generation.
    /// </summary>
    ProjectTests = 3
}
