using System;
using System.Diagnostics.CodeAnalysis;

namespace Inno.Editor.Interactions;

/// <summary>
/// Resolves started modules in the editor generation serving the current lifecycle callback.
/// </summary>
/// <remarks>
/// During startup, a module becomes available when its start callback returns successfully.
/// During shutdown, remaining started modules stay available through their stop callback.
/// Quarantined modules are unavailable.
/// </remarks>
public interface IEditorModules
{
    /// <summary>
    /// Gets the first available module implementing the requested type in module start order.
    /// </summary>
    /// <typeparam name="TModule">
    /// The requested module type or capability interface.
    /// </typeparam>
    /// <returns>
    /// The live module. Use it within the current callback.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No available module implements the requested type.
    /// </exception>
    TModule Get<TModule>()
        where TModule : class;

    /// <summary>
    /// Resolves an optional module in module start order.
    /// </summary>
    /// <typeparam name="TModule">
    /// The requested module type or capability interface.
    /// </typeparam>
    /// <param name="module">
    /// Receives the live module when available. Use it within the current callback.
    /// </param>
    /// <returns>
    /// Whether a module was found in the current generation.
    /// </returns>
    bool TryGet<TModule>([NotNullWhen(true)] out TModule? module)
        where TModule : class;
}
