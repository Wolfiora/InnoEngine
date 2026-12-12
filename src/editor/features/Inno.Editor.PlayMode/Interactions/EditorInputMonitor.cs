using Inno.Input;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Observes the authoritative raw input and action results for the most recent Play frame.
/// </summary>
/// <param name="raw">The immutable raw snapshot, or the empty snapshot outside Play.</param>
/// <param name="actions">The immutable action results for the same frame, or the empty results outside Play.</param>
public sealed record EditorInputMonitor(InputSnapshot raw, InputActionFrame actions);
