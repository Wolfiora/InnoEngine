using System;

namespace Inno.Editor.Core;

/// <summary>
/// Identifies a key on an editor timeline and optionally describes its displayed span.
/// </summary>
/// <param name="id">
/// The stable, non-empty key identity within the timeline.
/// </param>
/// <param name="frame">
/// The zero-based frame of the key.
/// </param>
/// <param name="spanEndFrameExclusive">
/// The first frame outside the displayed span, or null to omit the span.
/// Use the timeline's frame count for a span that extends through the final frame.
/// </param>
public readonly record struct EditorTimelineKey(
    Guid id,
    int frame,
    int? spanEndFrameExclusive = null
);
