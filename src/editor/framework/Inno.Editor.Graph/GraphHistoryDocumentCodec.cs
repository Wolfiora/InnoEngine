using System;
using Inno.Core.Collections;
using Inno.Core.Serialization;

namespace Inno.Editor.Graph;

internal sealed class GraphHistoryDocumentCodec
{
    /// <summary>
    /// Encodes the supplied value into deterministic structured data.
    /// </summary>
    /// <param name="document">
    /// The document consumed by encode; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="serialization">
    /// The serialization consumed by encode; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public byte[] Encode(
        GraphDocument document,
        SerializationRegistry serialization
    ) {
        var graphCodec = new GraphDocumentCodec();
        return graphCodec.Encode(document, serialization);
    }

    /// <summary>
    /// Decodes deterministic structured data into a validated value.
    /// </summary>
    /// <param name="bytes">
    /// The complete immutable byte payload consumed by this operation.
    /// </param>
    /// <param name="serialization">
    /// The serialization consumed by decode; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated graph document that represents the completed operation.
    /// </returns>
    public GraphDocument Decode(
        ReadOnlySpan<byte> bytes,
        SerializationRegistry serialization
    ) {
        var graphCodec = new GraphDocumentCodec();
        return graphCodec.Decode(bytes, serialization);
    }
}
