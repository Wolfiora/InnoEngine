using System;
using System.Linq;
using System.Reflection;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    private static QueryRegistration[] CreateQueryRegistrations(
        TypeCacheSnapshot types,
        EditorExtensionActivator activator
    ) {
        QueryRegistration[] queries = types.GetTypesWithAttribute<EditorQueryAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
            .Select(type => (type, attribute: type.GetCustomAttribute<EditorQueryAttribute>(false)!))
            .Select(value => new QueryRegistration(
                value.attribute.query,
                EditorXmlDocumentation.Describe(value.type, value.attribute.description),
                value.type,
                activator.CreateExtension<EditorQuery>(value.type)
            ))
            .ToArray();
        string? duplicate = queries.GroupBy(static value => value.id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Editor query '{duplicate}' is declared more than once.");
        }
        return queries;
    }

    internal sealed record QueryRegistration(
        string id,
        string description,
        Type type,
        EditorQuery query
    );
}
