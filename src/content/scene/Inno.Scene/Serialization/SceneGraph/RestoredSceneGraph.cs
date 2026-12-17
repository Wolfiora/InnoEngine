using System;
using System.Collections.Generic;
using Inno.Scene;

namespace Inno.Scene;

internal sealed record RestoredSceneGraph(
    IReadOnlyDictionary<Guid, GameObject> objects,
    IReadOnlyDictionary<Guid, GameBehavior> components,
    IReadOnlyList<(GameBehavior component, byte[] state)> componentStates,
    IReadOnlyList<EngineObject> missingPlaceholders,
    IReadOnlyList<KeyValuePair<Guid, Guid>> missingReferenceAliases
);
