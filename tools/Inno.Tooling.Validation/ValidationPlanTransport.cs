using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Inno.Build.Toolchains;

namespace Inno.Tooling.Validation;

internal sealed class ValidationPlanTransport(
    string root,
    string dotnet
) {
    private readonly KeyValuePair<string, string>[] m_locations = Locations(root, dotnet);

    internal string Logical(string value)
    {
        foreach (KeyValuePair<string, string> location in m_locations)
        {
            foreach (string path in new[]
            {
                location.Value,
                location.Value.Replace('\\', '/')
            }.Distinct(StringComparer.Ordinal)
            ) {
                value = Regex.Replace(
                    value,
                    Regex.Escape(path) + "(?=$|[/\\\\;])",
                    _ => location.Key,
                    OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None
                );
            }
        }
        return value;
    }

    internal static byte[] Write(ValidationPlan plan)
    {
        var transport = new ValidationPlanTransport(plan.root, plan.dotnet);
        JsonNode document = JsonSerializer.SerializeToNode(plan)!;
        return JsonSerializer.SerializeToUtf8Bytes(
            Rewrite(document, transport.Logical),
            new JsonSerializerOptions { WriteIndented = true }
        );
    }

    internal static ValidationPlan Read(
        string path,
        string root,
        string dotnet
    ) {
        JsonNode document = JsonNode.Parse(File.ReadAllBytes(path))
                            ?? throw new InvalidDataException("The portable validation plan is empty.");
        if (document["root"]?.GetValue<string>() != "${workspace}")
        {
            throw new InvalidDataException("A validation plan must declare a logical workspace binding.");
        }
        var transport = new ValidationPlanTransport(root, dotnet);
        return Rewrite(document, transport.Physical).Deserialize<ValidationPlan>()
               ?? throw new InvalidDataException("The portable validation plan could not be bound.");
    }

    private string Physical(string value)
    {
        foreach (KeyValuePair<string, string> location in m_locations)
        {
            value = value.Replace(location.Key, location.Value, StringComparison.Ordinal);
        }
        return value;
    }

    private static JsonNode Rewrite(
        JsonNode node,
        Func<string, string> replace
    ) {
        if (node is JsonObject record)
        {
            return new JsonObject(
                record.Select(
                    pair => new KeyValuePair<string, JsonNode?>(
                        replace(pair.Key),
                        pair.Value is null ? null : Rewrite(pair.Value, replace)
                    )
                )
            );
        }
        if (node is JsonArray array)
        {
            return new JsonArray(array.Select(value => value is null ? null : Rewrite(value, replace)).ToArray());
        }
        if (node is JsonValue value && value.TryGetValue(out string? text))
        {
            return JsonValue.Create(replace(text))!;
        }
        return node.DeepClone();
    }

    private static KeyValuePair<string, string>[] Locations(
        string root,
        string dotnet
    ) {
        string host = Path.IsPathFullyQualified(dotnet) ? dotnet : ToolchainEnvironment.ResolveExecutable(dotnet);
        string nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["${workspace}"] = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
            ["${dotnet}"] = Path.GetDirectoryName(Path.GetFullPath(host))!,
            ["${nuget}"] = Path.GetFullPath(nuget)
        }.OrderByDescending(static pair => pair.Value.Length).ToArray();
    }
}
