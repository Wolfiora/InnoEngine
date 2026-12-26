using System;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Associates an asset editor with an imported asset type.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class AssetEditorAttribute : Attribute
{
    /// <summary>
    /// Declares one concrete asset handled by an <see cref="IAssetEditor"/>. Repeat for additional targets.
    /// </summary>
    /// <param name="assetType">
    /// The imported asset type handled by the editor.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The asset type is null.
    /// </exception>
    public AssetEditorAttribute(Type assetType)
        : this(assetType, false, 0) {}

    /// <summary>
    /// Creates an asset-editor registration for an imported runtime asset type.
    /// </summary>
    /// <param name="assetType">
    /// The imported asset type handled by the editor.
    /// </param>
    /// <param name="useForChildren">
    /// Whether the editor may also handle assignable derived asset types.
    /// </param>
    /// <param name="priority">
    /// The tie-breaking priority after exactness and inheritance distance.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="assetType"/> is <see langword="null"/>.
    /// </exception>
    [ScriptingApiIgnore]
    public AssetEditorAttribute(
        Type assetType,
        bool useForChildren,
        int priority = 0
    ) {
        ArgumentNullException.ThrowIfNull(assetType);
        this.assetType = assetType;
        this.useForChildren = useForChildren;
        this.priority = priority;
    }

    /// <summary>
    /// Gets the imported asset type handled by the editor.
    /// </summary>
    public Type assetType { get; }

    /// <summary>
    /// Gets whether derived asset types are accepted.
    /// </summary>
    [ScriptingApiIgnore]
    public bool useForChildren { get; }

    /// <summary>
    /// Gets the tie-breaking priority.
    /// </summary>
    [ScriptingApiIgnore]
    public int priority { get; }
}
