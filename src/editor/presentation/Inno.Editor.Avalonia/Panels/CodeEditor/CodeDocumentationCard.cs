using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal static partial class CodeDocumentationCard
{
    internal static Control? Create(
        string description,
        Func<string, IBrush?> brush
    ) {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }
        string[] lines = description.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string signature = lines[0];
        var card = new StackPanel { Spacing = 8, MaxWidth = 460, Classes = { "code-doc" } };
        var heading = new TextBlock { Classes = { "code-doc-signature" }, TextWrapping = TextWrapping.Wrap };
        int position = 0;
        foreach (Match token in SignatureTokens().Matches(signature))
        {
            AddRun(signature[position..token.Index]);
            AddRun(token.Value, token.Groups["keyword"].Success ? "CodeSyntax.keyword" : "CodeSyntax.method");
            position = token.Index + token.Length;
        }
        AddRun(signature[position..]);
        card.Children.Add(heading);

        List<string> summary = [];
        List<(string name, string text)> parameters = [];
        List<string> returns = [];
        bool readingReturns = false;
        foreach (string line in lines.AsSpan(1))
        {
            if (string.Equals(line, "Returns:", StringComparison.Ordinal))
            {
                readingReturns = true;
            }
            else if (line.StartsWith("Returns: ", StringComparison.Ordinal))
            {
                returns.Add(line["Returns: ".Length..]);
                readingReturns = true;
            }
            else if (ParameterLine().Match(line) is { Success: true } parameter)
            {
                parameters.Add((parameter.Groups["name"].Value, parameter.Groups["text"].Value));
                readingReturns = false;
            }
            else if (readingReturns)
            {
                returns.Add(line);
            }
            else
            {
                summary.Add(line);
            }
        }
        if (summary.Count > 0)
        {
            card.Children.Add(Body(string.Join('\n', summary)));
            if (parameters.Count > 0 || returns.Count > 0)
            {
                card.Children.Add(new Border { Classes = { "code-doc-divider" } });
            }
        }
        if (parameters.Count > 0)
        {
            var section = new StackPanel { Spacing = 4, Children = { SectionTitle("Parameters") } };
            foreach ((string name, string text) in parameters)
            {
                TextBlock row = Body(string.Empty);
                row.Inlines!.Add(new Run(name) { Classes = { "code-doc-parameter" } });
                row.Inlines.Add(new Run("  —  " + text));
                section.Children.Add(row);
            }
            card.Children.Add(section);
        }
        if (returns.Count > 0)
        {
            card.Children.Add(new StackPanel
            {
                Spacing = 4,
                Children = { SectionTitle("Returns"), Body(string.Join('\n', returns)) }
            });
        }
        return new Border { Classes = { "code-doc-surface" }, Child = card };

        void AddRun(
            string text,
            string? resource = null
        ) {
            if (text.Length != 0)
            {
                var run = new Run(text);
                if (resource is not null && brush(resource) is { } foreground)
                {
                    run.Foreground = foreground;
                }
                heading.Inlines!.Add(run);
            }
        }
    }

    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock SectionTitle(string text) => new() { Text = text, Classes = { "code-doc-section" } };

    [GeneratedRegex(
        @"\b(?<keyword>public|private|protected|internal|static|readonly|async|ref|in|out|void|bool|byte|short|int|long|"
        + @"uint|ulong|half|float[234]?|double|decimal|string|object|char|true|false|null|vec[234])\b|\b\w+(?=\()",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex SignatureTokens();

    [GeneratedRegex(@"^(?<name>[\p{L}_][\p{L}\p{N}_]*):\s+(?<text>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterLine();
}
