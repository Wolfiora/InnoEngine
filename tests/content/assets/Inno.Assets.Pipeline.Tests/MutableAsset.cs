using System;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Assets.Pipeline.Tests;

[StableTypeID("fa17dc36-b9cc-4187-b5da-72906ad00505")]
internal sealed class MutableAsset : AssetObject
{
    internal bool rejectPayloadChanges;

    [SerializableProperty]
    internal string value { get; set; } = string.Empty;

    protected override void OnRuntimePayloadChanged(
        ReadOnlyMemory<byte> previousPayload,
        ReadOnlyMemory<byte> currentPayload
    ) {
        if (rejectPayloadChanges)
        {
            throw new InvalidOperationException("This instance rejected the new payload.");
        }
    }
}
