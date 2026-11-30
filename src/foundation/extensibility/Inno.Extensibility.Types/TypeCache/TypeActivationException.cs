using System;

namespace Inno.Extensibility.Types;

/// <summary>
/// Propagates an extension failure and its verified candidate ownership through the existing reload transaction.
/// </summary>
/// <remarks>
/// The inner exception is transient and may retain plugin code. Persistent diagnostics must copy its text and
/// the neutral failure record, then release this exception before checking generation collection.
/// </remarks>
public sealed class TypeActivationException : InvalidOperationException
{
    internal TypeActivationException(
        TypeActivationFailure failure,
        Exception cause
    ) : base($"Could not {failure.operation} '{failure.typeName}' in candidate catalog {failure.catalogVersion}.", cause)
    {
        this.failure = failure;
    }

    /// <summary>
    /// Gets immutable candidate ownership that can safely outlive this exception and its assembly generation.
    /// </summary>
    public TypeActivationFailure failure { get; }
}
