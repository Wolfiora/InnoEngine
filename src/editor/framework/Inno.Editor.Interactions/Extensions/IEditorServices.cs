using System;
using System.Diagnostics.CodeAnalysis;

namespace Inno.Editor.Interactions;

/// <summary>
/// Resolves the fixed, read-only host services that the engine composed for the current editor workspace.
/// </summary>
/// <remarks>
/// The service list is assembled once by the host and cannot be extended by modules or plugins. Services retrieved
/// in <see cref="EditorModule"/> start callbacks may be cached until the matching stop callback.
/// </remarks>
public interface IEditorServices
{
    /// <summary>
    /// Gets the single host service assignable to the requested contract.
    /// </summary>
    /// <typeparam name="TService">
    /// The requested service type or contract interface.
    /// </typeparam>
    /// <returns>
    /// The host-owned service. It outlives every module generation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No host service implements the requested contract, or more than one does.
    /// </exception>
    TService Get<TService>()
        where TService : class;

    /// <summary>
    /// Attempts to resolve an optional host service.
    /// </summary>
    /// <typeparam name="TService">
    /// The requested service type or contract interface.
    /// </typeparam>
    /// <param name="service">
    /// Receives the host-owned service when exactly one implements the contract; otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when one host service implements the contract; otherwise <see langword="false"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// More than one host service implements the requested contract.
    /// </exception>
    bool TryGet<TService>([NotNullWhen(true)] out TService? service)
        where TService : class;
}
