using System;

namespace Inno.Core.Serialization;

/// <summary>
/// Borrows a named converter field for the lifetime of its owning operation.
/// </summary>
/// <param name="name">
/// The exact serialized key.
/// </param>
/// <param name="type">
/// Declared field type, including for nulls and empty collections.
/// </param>
/// <param name="value">
/// The current field value. References remain owned by their original scope.
/// </param>
public readonly record struct SerializationField(
    string name,
    Type type,
    object? value
);
