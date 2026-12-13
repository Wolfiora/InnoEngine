using System.IO;
using System.Threading;
using BGCS;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class TargetBindingGeneration
{
    private readonly BindingGenerationDiagnostics m_bindingGenerationDiagnostics = new();
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();

    internal void Generate(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        GenerationRequest loaded,
        BindingGenerationPublication publication,
        string fingerprint,
        CancellationToken cancellationToken
    ) {
        string native = Path.Combine(publication.targetCandidate, "Native");
        string managed = Path.Combine(publication.targetCandidate, "Generated");
        m_bindingGenerationDiagnostics.Generate(context, definition, loaded, publication.bgcsCandidate, native, managed, cancellationToken);
        if (definition.request.checkOnly)
        {
            BindingGenerationDiagnostics.RequireEqual(managed, Path.Combine(publication.managedDestination, "Generated"), true);
            BindingGenerationDiagnostics.RequireEqual(native, Path.Combine(publication.managedDestination, "Native"), false);
        }
        else
        {
            m_buildArtifactManifest.Write(publication.targetCandidate, fingerprint, ["Native", "Generated"], context);
        }
    }

    internal static NativeBindingGenerationDescriptor Describe(
        string ownerDirectory,
        string destination,
        string fingerprint,
        bool usesRuntimeImports
    ) => new()
    {
        fingerprint = fingerprint,
        usesRuntimeImports = usesRuntimeImports,
        artifactDirectory = destination,
        artifactOwnerDirectory = ownerDirectory,
        bindingsPath = Path.Combine(destination, "Generated", "Bindings.cs"),
        nativeDirectory = Path.Combine(destination, "Native")
    };
}
