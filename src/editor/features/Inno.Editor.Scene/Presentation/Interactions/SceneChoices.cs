using System;

namespace Inno.Editor.Scene;

internal sealed record SceneChoices(
    Guid? sceneID,
    string? selected,
    SceneChoice[] choices,
    float width,
    float height
);

internal sealed record SceneChoice(
    string id,
    string label
);
