using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Scene;

[RequiresSerializationConverter]
internal sealed class SceneSubtreeState(IReadOnlyList<GameObject> roots) : ISerializable
{
    internal IReadOnlyList<GameObject> roots { get; } = roots;

    internal bool freshIdentities { get; init; }
}
