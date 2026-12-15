using System;
using System.Diagnostics.CodeAnalysis;

namespace Inno.Editor.Interactions;

/// <summary>
/// Resolves modules in the editor generation serving the current lifecycle callback.
/// </summary>
/// <remarks>
/// A request made from <see cref="EditorModule"/> start callbacks starts a registered target module on demand and
/// records it as a dependency of the caller. Dependencies start before, update before and stop after their
/// dependents. A module retrieved during start may be cached until the caller's stop callback; stopped instances are
/// discarded and a later start uses new instances. Quarantined modules are unavailable.
/// </remarks>
public interface IEditorModules
{
    /// <summary>
    /// Gets the first registered module implementing the requested type in identifier order.
    /// </summary>
    /// <typeparam name="TModule">
    /// The requested module type or capability interface.
    /// </typeparam>
    /// <returns>
    /// The live module. Values retrieved during start may be cached until stop.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No available module implements the requested type, or starting it would create a dependency cycle.
    /// </exception>
    TModule Get<TModule>()
        where TModule : class;

    /// <summary>
    /// Resolves an optional module, starting it on demand during a start callback.
    /// </summary>
    /// <typeparam name="TModule">
    /// The requested module type or capability interface.
    /// </typeparam>
    /// <param name="module">
    /// Receives the live module when available; otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// Whether a module was found in the current generation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Starting the requested module would create a dependency cycle.
    /// </exception>
    bool TryGet<TModule>([NotNullWhen(true)] out TModule? module)
        where TModule : class;
}
