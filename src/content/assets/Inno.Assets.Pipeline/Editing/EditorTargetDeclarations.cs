using System;
using System.Collections.Generic;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Validates one set of competing editor declarations before the generation creates any of their instances.
/// </summary>
public sealed class EditorTargetDeclarations
{
    private readonly Dictionary<(Type target, string? property, int priority), Type> m_providers = [];

    /// <summary>
    /// Reserves an exact target for one editor. An editor accepting descendants also owns its exact match.
    /// </summary>
    /// <typeparam name="TEditor">
    /// The contract required by the declaration.
    /// </typeparam>
    /// <param name="provider">
    /// The type carrying the declaration.
    /// </param>
    /// <param name="target">
    /// The type being edited.
    /// </param>
    /// <param name="property">
    /// The property name for a drawer, or null for a whole object.
    /// </param>
    /// <param name="priority">
    /// The selection priority for editors that support ranked matches.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The provider or target is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The provider cannot implement the contract or another declaration already owns the same match.
    /// </exception>
    public void Declare<TEditor>(
        Type provider,
        Type target,
        string? property = null,
        int priority = 0
    ) {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(target);
        if (provider.IsAbstract || provider.ContainsGenericParameters || !typeof(TEditor).IsAssignableFrom(provider))
        {
            throw new InvalidOperationException(
                $"Editor '{provider.FullName}' for '{target.FullName}' must be a concrete {typeof(TEditor).Name}."
            );
        }

        (Type, string?, int) key = (target, property, priority);
        if (!m_providers.TryAdd(key, provider))
        {
            string name = property is null ? target.FullName ?? target.Name : $"{target.FullName}.{property}";
            throw new InvalidOperationException(
                $"Duplicate editor target '{name}' at priority {priority} declared by '{m_providers[key].FullName}' and '{provider.FullName}'."
            );
        }
    }
}
