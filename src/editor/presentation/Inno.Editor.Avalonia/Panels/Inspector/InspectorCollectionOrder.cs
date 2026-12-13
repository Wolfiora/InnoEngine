using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorCollectionOrder(
    Dictionary<string, string[]> orders,
    string path
) {
    internal bool hasOrder => orders.ContainsKey(path);

    internal IEnumerable<int> Indices(IEnumerable<string> identities)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (orders.TryGetValue(path, out string[]? saved))
        {
            foreach (string? identity in saved ?? [])
            {
                if (identity is not null)
                {
                    _ = ranks.TryAdd(identity, ranks.Count);
                }
            }
        }
        string[] keys = identities.ToArray();
        return Enumerable.Range(0, keys.Length).OrderBy(index => ranks.GetValueOrDefault(keys[index], int.MaxValue));
    }

    internal void Save(IEnumerable<string> identities) => orders[path] = identities.ToArray();
}
