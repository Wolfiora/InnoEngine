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
internal sealed class EditorXmlDocumentation
{
    private readonly IReadOnlyDictionary<string, string> m_empty = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<Assembly, IReadOnlyDictionary<string, string>> m_summaries = new();

    internal string Describe(
        Type type,
        string authored
    ) => string.IsNullOrWhiteSpace(authored) ? Summary(type) : authored;

    internal string Summary(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        IReadOnlyDictionary<string, string> summaries = m_summaries.GetValue(type.Assembly, Load);
        string member = "T:" + (type.FullName ?? type.Name).Replace('+', '.');
        return summaries.TryGetValue(member, out string? summary) ? summary : string.Empty;
    }

    private IReadOnlyDictionary<string, string> Load(Assembly assembly)
    {
        // Module loading shadow-copies the compiler XML beside each assembly; dynamic assemblies have no documentation file.
        string location = assembly.IsDynamic ? string.Empty : assembly.Location;
        if (location.Length == 0)
        {
            return m_empty;
        }
        string path = Path.ChangeExtension(location, ".xml");
        if (!File.Exists(path))
        {
            return m_empty;
        }
        try
        {
            return XDocument.Load(path)
                .Descendants("member")
                .Select(static member => (name: (string?)member.Attribute("name") ?? string.Empty, summary: member.Element("summary")))
                .Where(static value => value.name.StartsWith("T:", StringComparison.Ordinal) && value.summary is not null)
                .GroupBy(static value => value.name, StringComparer.Ordinal)
                .ToDictionary(static group => group.Key, group => Normalize(group.First().summary!), StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return m_empty;
        }
    }

    private string Normalize(XElement summary)
    {
        IEnumerable<string> parts = summary.Nodes().Select(node => node switch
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

    private string ShortName(string cref)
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
