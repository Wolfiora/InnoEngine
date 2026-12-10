using Inno.Core.Mathematics;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes the current Scene viewport frame.
/// </summary>
/// <param name="size">
/// The logical width and height.
/// </param>
/// <param name="pixelWidth">
/// The output width in physical pixels.
/// </param>
/// <param name="pixelHeight">
/// The output height in physical pixels.
/// </param>
/// <param name="deltaTime">
/// The time elapsed since the preceding frame, in seconds.
/// </param>
public readonly record struct EditorSceneViewSample(
    Vector2 size,
    int pixelWidth,
    int pixelHeight,
    float deltaTime
);
