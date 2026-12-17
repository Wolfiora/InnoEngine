using System;
using Inno.Extensibility.Types;

namespace Inno.Scene;

/// <summary>
/// Creates component instances without retaining runtime type or constructor caches.
/// </summary>
internal sealed class ComponentFactory
{
    internal GameBehavior Create(
        Type componentType,
        TypeCacheSnapshot types
    ) {
        ArgumentNullException.ThrowIfNull(componentType);
        ArgumentNullException.ThrowIfNull(types);
        if (!typeof(GameBehavior).IsAssignableFrom(componentType) || componentType.IsAbstract || !componentType.IsClass)
        {
            throw new ArgumentException($"Type '{componentType.FullName}' is not a concrete GameBehavior.", nameof(componentType));
        }
        return (GameBehavior)types.CreateInstance(componentType);
    }
}
