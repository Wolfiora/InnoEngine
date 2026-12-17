namespace Inno.Editor.Core.Tests;

public sealed class EditorActionProbe
{
    internal int deferredCount { get; set; }
    internal int historyValue { get; set; }
    internal bool rejectUndo { get; set; }
    internal int multiShortcutCount { get; set; }
    internal int parameterizedCount { get; set; }
    internal string received { get; set; } = string.Empty;
    internal string? argument { get; set; }
    internal int captureCount { get; set; }
    internal int disposeCount { get; set; }
    internal bool isChecked { get; set; }
    internal int toolbarCount { get; set; }
}
