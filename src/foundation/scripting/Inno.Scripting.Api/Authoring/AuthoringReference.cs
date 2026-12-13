using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Declares an asset picker using a stable engine asset type.
/// </summary>
/// <param name="label">
/// Host field caption.
/// </param>
/// <param name="assetTypeID">
/// Stable identity of the selectable asset type.
/// </param>
public sealed record AuthoringReference(
    string label,
    Guid assetTypeID
);
