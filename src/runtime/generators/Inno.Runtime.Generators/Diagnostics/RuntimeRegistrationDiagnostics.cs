using Microsoft.CodeAnalysis;

namespace Inno.Runtime.Generators;

internal sealed class RuntimeRegistrationDiagnostics
{
    private readonly DiagnosticDescriptor m_unavailableConstruction = new(
        "INNORUN002",
        "Static converter construction is unavailable",
        "Serialization converter '{0}' cannot be linked: {1}",
        "Architecture",
        DiagnosticSeverity.Error,
        true
    );

    internal void ReportUnavailable(
        SourceProductionContext output,
        INamedTypeSymbol type,
        string reason
    ) => output.ReportDiagnostic(
        Diagnostic.Create(
            m_unavailableConstruction,
            type.Locations.Length == 0 ? Location.None : type.Locations[0],
            type.ToDisplayString(),
            reason
        )
    );
}
