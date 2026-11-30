using Inno.Core.Logging;
using Inno.Core.Serialization;

namespace Inno.Editor.Diagnostics;

/// <summary>
/// Selects retained Console entries for <c>editor/logs</c>.
/// </summary>
public sealed class EditorLogFilter : ISerializable
{
    /// <summary>
    /// Gets or sets the cursor; only entries with a greater sequence are returned.
    /// </summary>
    [SerializableProperty]
    public long afterSequence { get; set; }

    /// <summary>
    /// Gets or sets the lowest log level to return.
    /// </summary>
    [SerializableProperty]
    public LogLevel minimumLevel { get; set; }
}
