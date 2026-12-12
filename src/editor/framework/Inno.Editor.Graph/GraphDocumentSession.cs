using System;
using Inno.Core.Collections;
using Inno.Core.Identity;

namespace Inno.Editor.Graph;

internal sealed class GraphDocumentSession(
    GraphDocument document,
    ReadOnlyMemory<byte> baseline
) : IdentityObject
{
    internal GraphDocument document { get; set; } = document;
    internal ReadOnlyMemory<byte> savedContent { get; set; } = baseline;
    internal ulong revision { get; set; }
    internal bool isDirty { get; set; }
    internal bool available { get; set; } = true;

    internal void Advance(ReadOnlySpan<byte> content)
    {
        revision++;
        isDirty = !content.SequenceEqual(savedContent.Span);
    }
}
