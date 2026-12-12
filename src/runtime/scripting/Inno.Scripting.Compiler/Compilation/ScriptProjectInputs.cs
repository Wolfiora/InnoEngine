namespace Inno.Scripting.Compiler;

internal sealed record ScriptProjectInputs(
    ScriptCompilerOptions owner,
    ScriptSourceSet sources,
    ScriptCompilationEnvironment environment,
    ScriptApiProfile runtimeApi,
    ScriptApiProfile editorApi
);
