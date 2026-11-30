using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reads type summaries from the compiler-generated XML documentation beside an extension assembly.
/// </summary>
internal static class EditorXmlDocumentation
{
    private static readonly IReadOnlyDictionary<string, string> EMPTY = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Assembly, IReadOnlyDictionary<string, string>> SUMMARIES = new();

    internal static string Describe(
        Type type,
        string authored
    ) => string.IsNullOrWhiteSpace(authored) ? Summary(type) : authored;

    internal static string Summary(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        IReadOnlyDictionary<string, string> summaries = SUMMARIES.GetValue(type.Assembly, Load);
        string member = "T:" + (type.FullName ?? type.Name).Replace('+', '.');
        return summaries.TryGetValue(member, out string? summary) ? summary : string.Empty;
    }

    private static IReadOnlyDictionary<string, string> Load(Assembly assembly)
    {
        // Module loading shadow-copies the compiler XML beside each assembly; dynamic assemblies have no documentation file.
        string location = assembly.IsDynamic ? string.Empty : assembly.Location;
        if (location.Length == 0)
        {
            return EMPTY;
        }
        string path = Path.ChangeExtension(location, ".xml");
        if (!File.Exists(path))
        {
            return EMPTY;
        }
        try
        {
            return XDocument.Load(path)
                .Descendants("member")
                .Select(static member => (name: (string?)member.Attribute("name") ?? string.Empty, summary: member.Element("summary")))
                .Where(static value => value.name.StartsWith("T:", StringComparison.Ordinal) && value.summary is not null)
                .GroupBy(static value => value.name, StringComparer.Ordinal)
                .ToDictionary(static group => group.Key, static group => Normalize(group.First().summary!), StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return EMPTY;
        }
    }

    private static string Normalize(XElement summary)
    {
        IEnumerable<string> parts = summary.Nodes().Select(static node => node switch
        {
            XText text => text.Value,
            XElement element when element.Attribute("cref") is XAttribute cref => ShortName(cref.Value),
            XElement element when element.Attribute("name") is XAttribute name => name.Value,
            XElement element when element.Attribute("langword") is XAttribute word => word.Value,
            XElement element => element.Value,
            _ => string.Empty
        });
        return string.Join(' ', string.Concat(parts).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string ShortName(string cref)
    {
        string name = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
        int arguments = name.IndexOf('(');
        if (arguments >= 0)
        {
            name = name[..arguments];
        }
        int separator = name.LastIndexOf('.');
        return separator >= 0 ? name[(separator + 1)..] : name;
    }
}
