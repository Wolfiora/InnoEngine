using System;
using Inno.Core.Diagnostics;

namespace Inno.Assets.Pipeline;

internal sealed class AssetPipelineDiagnosticPublisher
{
    private const string SOURCE_DATABASE_GROUP = "Asset Source Database";

    private readonly DiagnosticSource m_sourceDatabase = new(
        "inno.assets.pipeline/source-database",
        SOURCE_DATABASE_GROUP
    );

    private readonly DiagnosticHub m_diagnostics;

    internal AssetPipelineDiagnosticPublisher(DiagnosticHub diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_diagnostics = diagnostics;
    }

    internal void PublishSourceDatabaseFailure(
        Exception refreshException,
        Exception recoveryException
    ) {
        ArgumentNullException.ThrowIfNull(refreshException);
        ArgumentNullException.ThrowIfNull(recoveryException);
        m_diagnostics.Set(
            m_sourceDatabase,
            [
            new Diagnostic(
                DiagnosticSeverity.Error,
                "ASSET-SOURCE",
                $"Incremental refresh failed: {refreshException.Message} "
                + $"Recovery rescan failed: {recoveryException.Message}"
            )
            ]
        );
    }

    internal void ResolveSourceDatabase() => m_diagnostics.Clear(m_sourceDatabase);
}
