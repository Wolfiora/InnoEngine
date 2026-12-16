using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Identifies a runtime module by its stable declaration ID.
/// </summary>
public readonly record struct RuntimeModuleID
{
    /// <summary>
    /// Creates a stable runtime module identifier.
    /// </summary>
    /// <param name="value">
    /// The non-empty protocol identifier.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="value"/> is empty.
    /// </exception>
    public RuntimeModuleID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.value = value;
    }

    /// <summary>
    /// Gets the stable protocol value.
    /// </summary>
    public string value { get; }

    /// <summary>
    /// Gets whether this identifier contains a usable protocol value.
    /// </summary>
    public bool isValid => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Formats the module identifier for diagnostics.
    /// </summary>
    /// <returns>
    /// The protocol value, or an empty string for an uninitialized value.
    /// </returns>
    public override string ToString() => value ?? string.Empty;
}
