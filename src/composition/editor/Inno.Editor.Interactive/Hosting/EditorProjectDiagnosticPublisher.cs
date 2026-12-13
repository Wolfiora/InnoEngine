using System;
using Inno.Core.Diagnostics;

namespace Inno.Editor.Interactive;

internal sealed class EditorProjectDiagnosticPublisher : IDisposable
{
    private const string PERSISTENCE_GROUP = "Project State Persistence";

    private string m_state = string.Empty;

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose() => ResolvePersistence();

    internal bool hasPersistenceFailure => !string.IsNullOrEmpty(m_state);

    internal bool PublishPersistenceFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string state = exception.ToString();
        if (string.Equals(m_state, state, StringComparison.Ordinal))
        {
            return false;
        }
        Inno.Core.Diagnostics.Diagnostics.Set(
            PERSISTENCE_GROUP,
            new Diagnostic(DiagnosticSeverity.Error, "EDITOR-PERSISTENCE", exception.Message)
        );
        m_state = state;
        return true;
    }

    internal void ResolvePersistence()
    {
        if (string.IsNullOrEmpty(m_state))
        {
            return;
        }
        Inno.Core.Diagnostics.Diagnostics.Clear(PERSISTENCE_GROUP);
        m_state = string.Empty;
    }
}
