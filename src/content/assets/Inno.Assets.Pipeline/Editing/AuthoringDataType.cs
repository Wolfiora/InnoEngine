using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Declares a native data template without transferring its implementation type.
/// </summary>
/// <param name="id">
/// Stable identity in the native source envelope.
/// </param>
/// <param name="name">
/// Qualified name used in the creation menu.
/// </param>
/// <param name="editor">
/// Whether the asset is restricted to authoring.
/// </param>
/// <param name="fields">
/// Ordered serialization schema.
/// </param>
/// <param name="hasEditor">
/// Whether the current worker provides a specialized editor for this type.
/// </param>
public sealed record AuthoringDataType(
    Guid id,
    string name,
    bool editor,
    IReadOnlyList<AuthoringDataField> fields,
    bool hasEditor = false
) {
    /// <summary>
    /// Gets the operations declared by the current editor generation.
    /// </summary>
    public AssetCommand[] commands { get; init; } = [];

    /// <summary>
    /// Gets the Editor value contracts accepting this asset, including declared asset base types.
    /// </summary>
    public string[] referenceContracts { get; init; } = [];

    /// <summary>
    /// Gets the worker generation that declared these operations.
    /// </summary>
    public long commandGeneration { get; init; }
}

/// <summary>
/// Describes a field by its closed value shape and reference identity.
/// </summary>
/// <param name="name">
/// Serialized member name.
/// </param>
/// <param name="shape">
/// Primitive, array, list, string dictionary or stable asset reference.
/// </param>
/// <param name="visibility">
/// Declared access rights.
/// </param>
public sealed record AuthoringDataField(
    string name,
    string shape,
    PropertyVisibility visibility
);
