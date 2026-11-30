using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Carries an explicit set of source draft assignments to one feature-owned editing action.
/// </summary>
/// <remarks>
/// Every entry is checked and decoded before publication. Duplicate sources and stale revisions reject the batch.
/// Publication uses the existing history transaction; cancellation restores already applied entries.
/// </remarks>
public sealed class AssetDraftEdit : ISerializable
{
    /// <summary>
    /// Gets or sets caller-owned assignments; the array must contain at least one distinct source.
    /// </summary>
    [SerializableProperty]
    public AssetDraftAssignment[] entries { get; set; } = [];
}
