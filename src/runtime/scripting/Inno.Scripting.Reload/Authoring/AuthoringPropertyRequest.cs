namespace Inno.Scripting.Reload;

/// <summary>
/// Requests a property read or an ordered replacement in the active script generation.
/// </summary>
/// <param name="name">
/// Serialized member name.
/// </param>
/// <param name="json">
/// Converted replacement JSON, including the literal null for a cleared value.
/// </param>
/// <param name="snapshot">
/// One scene-encoded replacement for a host-owned property. Omit both payloads for reads.
/// </param>
public sealed record AuthoringPropertyRequest(
    string name,
    string? json = null,
    byte[]? snapshot = null
);
