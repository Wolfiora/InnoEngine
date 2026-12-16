using System.Diagnostics.CodeAnalysis;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Provides read-only access to the current session's services.
/// </summary>
public interface IRuntimeServices
{
    /// <summary>
    /// Resolves exactly one implementation or reports a missing or ambiguous contract.
    /// </summary>
    /// <typeparam name="T">
    /// The contract to resolve.
    /// </typeparam>
    /// <returns>
    /// The implementation, valid until stop.
    /// </returns>
    T Get<T>()
        where T : class;

    /// <summary>
    /// Resolves an optional implementation, rejecting ambiguous contracts.
    /// </summary>
    /// <typeparam name="T">
    /// The contract to resolve.
    /// </typeparam>
    /// <param name="value">
    /// The implementation when present.
    /// </param>
    /// <returns>
    /// Whether an implementation is available.
    /// </returns>
    bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class;
}
