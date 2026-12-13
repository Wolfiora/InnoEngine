using System.Threading;
using BGCS;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class HostBindingGeneration
{
    private readonly BindingGenerationDiagnostics m_bindingGenerationDiagnostics = new();

    internal void Generate(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        GenerationRequest loaded,
        BindingGenerationPublication publication,
        string fingerprint,
        CancellationToken cancellationToken
    ) {
        string managed = publication.GetHostCandidate(publication.managedDestination);
        string native = publication.GetHostCandidate(publication.nativeDestination!);
        m_bindingGenerationDiagnostics.Generate(context, definition, loaded, publication.bgcsCandidate, native, managed, cancellationToken);
        if (definition.request.checkOnly)
        {
            m_bindingGenerationDiagnostics.RequireEqual(managed, publication.managedDestination, true);
            m_bindingGenerationDiagnostics.RequireEqual(native, publication.nativeDestination!, false);
        }
    }
}
