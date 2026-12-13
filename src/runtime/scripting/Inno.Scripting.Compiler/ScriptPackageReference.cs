using System;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Identifies one exact SDK package dependency declared by a script assembly.
/// </summary>
public sealed partial class ScriptPackageReference
{
    [JsonConstructor]
    internal ScriptPackageReference(
        string id,
        string version
    ) {
        this.id = id;
        this.version = version;
    }

    /// <summary>
    /// Gets the NuGet package ID.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets the exact NuGet package version.
    /// </summary>
    public string version { get; }

    internal static ScriptPackageReference Parse(string declaration)
    {
        Match match = DeclarationPattern().Match(declaration ?? string.Empty);
        if (!match.Success)
        {
            throw new ArgumentException($"Package reference '{declaration}' must specify an ID and exact version as ID@Version.");
        }
        return new ScriptPackageReference(match.Groups["id"].Value, match.Groups["version"].Value);
    }

    [GeneratedRegex(
        @"\A(?<id>[A-Za-z0-9][A-Za-z0-9._-]{0,99})@(?<version>[0-9]+(?:\.[0-9]+){0,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?)\z",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex DeclarationPattern();
}
