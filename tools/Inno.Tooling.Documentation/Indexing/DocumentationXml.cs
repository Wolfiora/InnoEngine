using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Inno.Tooling.Documentation.Indexing;

internal sealed record DocumentationXml(
    string[] summaries,
    string body
) {
    internal string summary => string.Join("\n\n", summaries);

    internal static DocumentationXml Read(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return new(["No XML description is available."], string.Empty);
        using XmlReader reader = XmlReader.Create(
            new StringReader(xml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
        );
        XElement root = XElement.Load(reader);
        string[] summaries = [];
        string body = string.Join(
            "\n\n",
            root.Elements()
                .GroupBy(element => element.Name.LocalName)
                .OrderBy(group => group.Key == "summary" ? 0 : 1)
                .Select(group =>
            {
                string heading = group.Key switch
                {
                    "summary" => string.Empty,
                    "remarks" => "Remarks",
                    "param" => "Parameters",
                    "typeparam" => "Type parameters",
                    "returns" => "Returns",
                    "value" => "Value",
                    "exception" => "Exceptions",
                    "example" => "Example",
                    "seealso" => "See also",
                    "inheritdoc" => throw new InvalidDataException("Resolve inherited XML before publishing API content."),
                    _ => throw new InvalidDataException("Unsupported API XML element: " + group.Key)
                };
                string[] parts = group.Select(element => element.Name.LocalName switch
                {
                    "summary" or "remarks" or "returns" or "value" or "example" => Children(element).Trim(),
                    "param" => "**Parameter `" + element.Attribute("name")?.Value + "`:** " + Children(element).Trim(),
                    "typeparam" => "**Type parameter `" + element.Attribute("name")?.Value + "`:** " + Children(element).Trim(),
                    "exception" => "**Exception `" + element.Attribute("cref")?.Value + "`:** " + Children(element).Trim(),
                    "seealso" => Node(element),
                    _ => throw new InvalidDataException("Unsupported API XML element: " + element.Name)
                }).Where(text => text.Length != 0).ToArray();
                if (group.Key == "summary")
                {
                    summaries = parts;
                    return string.Empty;
                }
                return parts.Length == 0 ? string.Empty : "## " + heading + "\n\n" + string.Join("\n\n", parts);
            })
                .Where(text => text.Length != 0)
        );
        return new(summaries, body.Length == 0 ? string.Empty : body + "\n");
    }

    private static string Children(XElement element) => string.Concat(element.Nodes().Select(Node));

    private static string Node(XNode node)
    {
        if (node is XText text)
        {
            return Regex.Replace(text.Value, @"\s+", " ")
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("<", "\\<", StringComparison.Ordinal)
                .Replace(">", "\\>", StringComparison.Ordinal)
                .Replace("[", "\\[", StringComparison.Ordinal)
                .Replace("]", "\\]", StringComparison.Ordinal)
                .Replace("*", "\\*", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal)
                .Replace("`", "\\`", StringComparison.Ordinal);
        }
        if (node is XComment) return string.Empty;
        if (node is not XElement element) throw new InvalidDataException("Unsupported XML documentation node.");
        return element.Name.LocalName switch
        {
            "see" or "seealso" => element.Attribute("href") is XAttribute href
                                  ? "[" + (element.Value.Length == 0 ? href.Value : element.Value) + "](" + href.Value + ")"
                                  : Code(
                                      (element.Attribute("cref") ?? element.Attribute("langword"))?.Value
                                      ?? throw new InvalidDataException("An XML reference requires cref, href or langword.")
                                  ),
            "paramref" or "typeparamref" => Code(
                element.Attribute("name")?.Value
                ?? throw new InvalidDataException("An XML parameter reference requires its name.")
            ),
            "c" => Code(element.Value),
            "code" => CodeBlock(element),
            "para" => "\n\n" + Children(element).Trim() + "\n\n",
            "b" or "strong" => "**" + Children(element) + "**",
            "i" or "em" => "*" + Children(element) + "*",
            "list" => List(element),
            "item" or "description" => Children(element),
            "term" => "**" + Children(element).Trim() + "** — ",
            // A manager lifetime declaration is an architecture-check protocol, not reader-facing prose.
            "lifetime" => string.Empty,
            _ => throw new InvalidDataException("Unsupported inline API XML element: " + element.Name)
        };
    }

    private static string Code(string value)
    {
        var fence = new string('`', Math.Max(1, Regex.Matches(value, "`+").Select(match => match.Length + 1).DefaultIfEmpty(1).Max()));
        return fence + (value.StartsWith('`') ? " " : string.Empty) + value + (value.EndsWith('`') ? " " : string.Empty) + fence;
    }

    private static string CodeBlock(XElement element)
    {
        string value = element.Value;
        string[] lines = value.ReplaceLineEndings("\n").Trim('\n').Split('\n');
        int indentation = lines
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Length - line.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();
        string code = string.Join('\n', lines.Select(line => line.Length >= indentation ? line[indentation..] : string.Empty));
        // XML code inside an example is executable C#; an unlabelled formula in remarks is explanatory text.
        // This is structural XML metadata, not a guess based on whether a snippet happens to compile.
        string? language = (string?)element.Attribute("language") ?? (string?)element.Attribute("lang");
        if (language is null && !element.Ancestors("example").Any() && !code.Contains('\n')) return Code(code.Trim());
        language ??= element.Ancestors("example").Any() ? "csharp" : "text";
        if (!Regex.IsMatch(language, "^[a-zA-Z0-9#+-]+$"))
        {
            throw new InvalidDataException("Invalid XML example language.");
        }
        var fence = new string('`', Math.Max(3, Regex.Matches(code, "`+").Select(match => match.Length + 1).DefaultIfEmpty(3).Max()));
        return "\n\n" + fence + language + "\n" + code + "\n" + fence + "\n\n";
    }

    private static string List(XElement element)
    {
        string kind = (string?)element.Attribute("type") ?? "bullet";
        XElement[] items = element.Elements("item").ToArray();
        if (items.Length == 0 || element.Elements().Any(child => child.Name.LocalName is not ("item" or "listheader")))
        {
            throw new InvalidDataException("An XML list requires supported, nonempty items.");
        }
        if (kind == "table")
        {
            XElement? header = element.Element("listheader");
            foreach (XElement row in element.Elements())
            {
                if (!row.Elements().Any() || row.Elements().Any(child => child.Name.LocalName is not ("term" or "description"))
                    || row.Elements("term").Count() > 1 || row.Elements("description").Count() > 1
                    || row.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))
                ) {
                    throw new InvalidDataException(
                        "An XML table requires explicit term and description cells; unstructured content cannot be discarded."
                    );
                }
            }
            string Cell(XElement? value)
                => value is null
                   ? string.Empty
                   : Children(value).Trim().Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
            return "\n\n| "
                   + (header is null ? "Term | Description" : Cell(header.Element("term")) + " | " + Cell(header.Element("description")))
                   + " |\n| --- | --- |\n"
                   + string.Join(
                       '\n',
                       items.Select(item => "| " + Cell(item.Element("term")) + " | " + Cell(item.Element("description")) + " |")
                   )
                   + "\n\n";
        }
        if (kind is not ("bullet" or "number")) throw new InvalidDataException("Unsupported XML list type: " + kind);
        string prefix = kind == "number" ? "1. " : "- ";
        return "\n\n" + string.Join(
            '\n',
            items.Select(item => (
                prefix + Children(item).Trim()
                    .Replace("\n", "\n" + new string(' ', prefix.Length), StringComparison.Ordinal)
            ))
        ) + "\n\n";
    }
}
