using System;

namespace Inno.Core.Logging;

/// <summary>
/// Identifies the isolated runtime session that produced a log entry.
/// </summary>
public readonly record struct LogSessionID
{
    private readonly Guid m_value;

    /// <summary>
    /// Creates a unique identifier for a new isolated runtime session.
    /// The default value represents process-level work.
    /// </summary>
    public LogSessionID()
    {
        m_value = Guid.NewGuid();
    }

    /// <summary>
    /// Gets whether this identifier names an isolated runtime session.
    /// </summary>
    public bool isAssigned => m_value != Guid.Empty;

    /// <summary>
    /// Returns the stable textual representation used by diagnostics and persisted logs.
    /// </summary>
    /// <returns>
    /// The lowercase hexadecimal identifier, or an empty string for process-level work.
    /// </returns>
    public override string ToString() => m_value == Guid.Empty ? string.Empty : m_value.ToString("N");
}
