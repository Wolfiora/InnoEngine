using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Extensibility.Types;

namespace Inno.Assets.Pipeline;

internal sealed class AssetChildContributorRegistry(TypeCatalog types) : TypeRegistry<AssetChildContributorRegistry.Entry[]>(types)
{
    /// <inheritdoc/>
    protected override Entry[] Build(TypeCacheSnapshot types)
    {
        var entries = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        foreach (TypeRef reference in types.GetTypesWithAttribute<AssetChildContributorAttribute>())
        {
            Type type = reference.Resolve(types);
            string id = type.GetCustomAttribute<AssetChildContributorAttribute>(inherit: false)!.id;
            if (entries.ContainsKey(id))
            {
                throw new InvalidOperationException($"Asset child contributor ID '{id}' is registered more than once.");
            }
            entries.Add(id, new Entry(id, CreateExtension<AssetChildContributor>(type)));
        }
        return entries.Values.ToArray();
    }

    /// <inheritdoc/>
    protected override void DisposeSnapshot(Entry[] snapshot)
        => DisposeExtensions(snapshot.Select(static entry => entry.contributor));

    internal bool Contains(string id) => current.Any(entry => entry.id == id);

    internal IEnumerable<Entry> For(Type parentType)
        => current.Where(entry => entry.contributor.parentType.IsAssignableFrom(parentType));

    internal readonly record struct Entry(
        string id,
        AssetChildContributor contributor
    );
}
