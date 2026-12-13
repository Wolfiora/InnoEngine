using System.Threading;

namespace Inno.Scripting.Compiler;

internal sealed record ScriptProjectInputs(
    ScriptCompilerOptions owner,
    ScriptSourceSet sources,
    ScriptCompilationEnvironment environment,
    ScriptApiProfile runtimeApi,
    ScriptApiProfile editorApi
) {
    internal ScriptProjectInputs(
        ScriptCompilerOptions owner,
        ScriptCompilationManifest manifest,
        FrameworkReferenceResolver framework,
        ScriptApiCatalog api,
        CancellationToken cancellationToken
    ) : this(
        owner,
        manifest.sources,
        framework.Resolve(manifest, cancellationToken),
        api.GetProfile(includeEditor: false),
        api.GetProfile(includeEditor: true)
    )
    {
        manifest.Verify(owner.presentationCompiler);
    }
}
