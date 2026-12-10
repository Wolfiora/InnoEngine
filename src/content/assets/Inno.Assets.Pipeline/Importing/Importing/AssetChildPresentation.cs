namespace Inno.Assets.Pipeline;

/// <summary>
/// Describes how an imported child is presented without affecting its identity or type.
/// </summary>
/// <param name="displayName">
/// The child label shown by asset browsers and pickers.
/// </param>
/// <param name="iconID">
/// An optional editor icon identifier. A null value uses the child type's icon.
/// </param>
public readonly record struct AssetChildPresentation(
    string displayName,
    string? iconID = null
);
