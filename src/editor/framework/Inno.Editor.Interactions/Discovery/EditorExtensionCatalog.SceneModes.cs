using System;
using System.Linq;
using System.Reflection;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    private static (TAttribute metadata, TExtension extension)[] CreateSceneRegistrations<TAttribute, TExtension>(
        TypeCacheSnapshot types,
        EditorExtensionActivator activator,
        Func<TAttribute, string> getID,
        Func<TAttribute, int> getOrder
    ) where TAttribute : Attribute
      where TExtension : class
    {
        (Type type, TAttribute metadata)[] declarations = types.GetTypesWithAttribute<TAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .Where(activator.CanCreate)
            .Select(static type => (type, type.GetCustomAttribute<TAttribute>(inherit: false)!))
            .OrderBy(item => getOrder(item.Item2))
            .ThenBy(item => getID(item.Item2), StringComparer.Ordinal)
            .ToArray();
        string? duplicate = declarations.GroupBy(item => getID(item.metadata), StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Scene {typeof(TExtension).Name} ID '{duplicate}' is duplicated.");
        }
        return declarations.Select(item => (item.metadata, activator.CreateExtension<TExtension>(item.type))).ToArray();
    }
}
