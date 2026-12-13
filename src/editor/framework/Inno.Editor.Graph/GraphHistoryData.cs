using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Graph;

internal sealed record GraphHistoryData(
    Guid documentID,
    byte[] before,
    byte[] after,
    long timestamp
) {
    /// <summary>
    /// The c kind value used as part of this type's public representation.
    /// </summary>
    public const string KIND = "editor.graph.document";
}
