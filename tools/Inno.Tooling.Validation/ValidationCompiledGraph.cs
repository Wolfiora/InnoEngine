using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Inno.Tooling.Validation;

internal sealed class ValidationCompiledGraph
{
    private ValidationCompiledGraph() {}

    internal static IEnumerable<JsonElement> Select(
        ValidationPlan plan,
        ValidationCheck check
    ) {
        JsonElement[] snapshots = plan.contexts[check.context ?? "managed"].sdkGraph.EnumerateArray().ToArray();
        Dictionary<string, JsonElement> instances = snapshots
            .SelectMany(static snapshot => snapshot.GetProperty("Instances").EnumerateArray())
            .ToDictionary(static instance => instance.GetProperty("Identity").GetString()!, StringComparer.Ordinal);
        string[] roots = check.kind is "build" or "test"
            ? [check.owner]
            : check.projects ?? check.inputs.Where(static input => input.StartsWith('@') && input is not ("@tooling" or "@native-sources"))
                .Select(static input => input[1..])
                .ToArray();
        var pending = new Queue<string>();
        foreach (string root in roots)
        {
            JsonElement snapshot = snapshots.Single(snapshot => (
                Path.GetRelativePath(plan.root, snapshot.GetProperty("Path").GetString()!).Replace('\\', '/') == root
            ));
            JsonElement entry = Entry(snapshot);
            pending.Enqueue(entry.GetProperty("Identity").GetString()!);
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out string? identity))
        {
            if (!visited.Add(identity))
            {
                continue;
            }
            if (!instances.TryGetValue(identity, out JsonElement instance))
            {
                throw new InvalidDataException("An actual compiled project instance has no captured owner: " + identity);
            }
            yield return instance;
            foreach (JsonElement reference in instance.GetProperty("References").EnumerateArray())
            {
                pending.Enqueue(reference.GetString()!);
            }
        }
    }

    internal static JsonElement Entry(JsonElement snapshot)
    {
        JsonElement properties = snapshot.GetProperty("GlobalProperties");
        return snapshot.GetProperty("Instances").EnumerateArray().Single(instance =>
            SameProperties(instance.GetProperty("GlobalProperties"), properties));
    }

    internal static bool SameProperties(
        JsonElement left,
        JsonElement right
    ) => left.EnumerateObject().Count(static pair => pair.Name != "IsGraphBuild")
         == right.EnumerateObject().Count(static pair => pair.Name != "IsGraphBuild")
         && right.EnumerateObject()
             .Where(static pair => pair.Name != "IsGraphBuild")
             .All(pair => left.TryGetProperty(pair.Name, out JsonElement value) && value.GetString() == pair.Value.GetString());
}
