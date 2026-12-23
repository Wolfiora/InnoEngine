using System.Collections.Generic;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Reports one device from the same Play frame as the evaluated actions.
/// </summary>
/// <param name="slot">
/// Identifies the connection within this worker generation. A reconnected device has a new slot.
/// </param>
/// <param name="typeID">
/// Stable device protocol name.
/// </param>
/// <param name="controls">
/// Control values before the action profile is applied.
/// </param>
public sealed record EditorInputDeviceReading(
    int slot,
    string typeID,
    IReadOnlyDictionary<string, double> controls
);
