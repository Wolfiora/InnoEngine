using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Declares a labeled property editor in the host inspector.
/// </summary>
/// <param name="typeID">
/// Stable identity of the inspected document type.
/// </param>
/// <param name="property">
/// Stable serialized field name.
/// </param>
/// <param name="label">
/// Caption for the host's versioned property command.
/// </param>
public sealed record AuthoringInspector(
    Guid typeID,
    string property,
    string label
);
