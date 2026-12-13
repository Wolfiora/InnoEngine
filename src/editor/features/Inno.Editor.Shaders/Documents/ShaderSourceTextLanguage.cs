using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

[EditorTextLanguage(ShaderFunctionDocuments.LANGUAGE_ID, "ShaderSource")]
internal sealed partial class ShaderSourceTextLanguage(
    AssetPipeline assets,
    IEditorInteractionHost interactions
) : IEditorTextLanguage
{
    private readonly EditorTextStyles m_editorTextStyles = new();
    private readonly UTF8Encoding m_utf8 = new(false, true);

    /// <inheritdoc/>
    public long inputRevision => assets.revision;

    /// <inheritdoc/>
    public EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        List<EditorTextSpan> spans = [];
        List<EditorTextDiagnostic> diagnostics = [];
        var symbols = new Dictionary<string, EditorTextSymbol>(StringComparer.Ordinal);
        foreach (Match match in SourceTokens().Matches(snapshot.text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            EditorTextStyle style = m_editorTextStyles.stringStyle;
            if (match.Groups["comment"].Success)
            {
                style = m_editorTextStyles.commentStyle;
            }
            else if (match.Groups["number"].Success)
            {
                style = m_editorTextStyles.numberStyle;
            }
            else if (match.Groups["delimiter"].Success)
            {
                style = m_editorTextStyles.delimiterStyle;
            }
            if (match.Groups["keyword"].Success)
            {
                style = m_editorTextStyles.keywordStyle;
                symbols.TryAdd(match.Value, new EditorTextSymbol(match.Value, "Shader source keyword"));
            }
            spans.Add(new EditorTextSpan(new EditorTextRange(match.Index, match.Length), style));
        }

        var path = new AssetPath(snapshot.assetPath);
        if (interactions.TryGetModule(out ShaderGraphDefinitions? definitions)
            && definitions is not null
            && assets.GetImportSettings(path).value is ShaderSourceImportSettings settings
        ) {
            bool hasPreamble = snapshot.text.StartsWith('\uFEFF');
            var source = new ShaderSourceFile(snapshot.assetPath, hasPreamble ? snapshot.text[1..] : snapshot.text);
            var resolver = new IncludeResolver(assets.CreateSourceStore(), assets.sourceMounts, path, m_utf8);
            foreach (string export in settings.exports ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(export)) continue;

                ShaderSourceAnalysis result = definitions.frontends.Analyze(
                    settings.languageId,
                    new ShaderSourceRequest(source, export, resolver)
                );
                if (result.function is { } function)
                {
                    string parameters = string.Join(
                        ", ",
                        function.parameters.Select(static parameter => $"{parameter.type.id} {parameter.name}")
                    );
                    symbols[function.name] = new EditorTextSymbol(
                        function.name,
                        $"{function.returnType.id} {function.name}({parameters})"
                    );
                    foreach (ShaderSourceParameter parameter in function.parameters)
                    {
                        symbols[parameter.name] = new EditorTextSymbol(parameter.name, $"{parameter.type.id} {parameter.name}");
                    }
                }
                foreach (ShaderSourceDiagnostic diagnostic in result.diagnostics)
                {
                    ShaderSourcePosition location = diagnostic.location;
                    bool inRoot = string.Equals(location.assetPath, snapshot.assetPath, StringComparison.Ordinal);
                    int offset = inRoot ? FindOffset(source.text, location) : -1;
                    if (offset >= 0 && hasPreamble)
                    {
                        offset++;
                    }
                    var textDiagnostic = new EditorTextDiagnostic(
                        offset >= 0 ? new EditorTextRange(offset, 1) : new EditorTextRange(-1, 0),
                        $"{location.assetPath}:{location.line}:{location.column}: {diagnostic.message}",
                        diagnostic.severity == DiagnosticSeverity.Error
                    );
                    diagnostics.Add(textDiagnostic);
                }
            }
        }
        return new(spans, symbols.Values.ToArray(), diagnostics.Distinct().ToArray());
    }

    private int FindOffset(
        string text,
        ShaderSourcePosition location
    ) {
        if (location.line < 1 || location.column < 1) return -1;

        int offset = 0;
        for (int line = 1; line < location.line; line++)
        {
            offset = text.IndexOf('\n', offset) + 1;
            if (offset == 0) return -1;
        }
        return Math.Min(text.Length, offset + location.column - 1);
    }

    [GeneratedRegex(
        """(?<comment>//[^\r\n]*|/\*[\s\S]*?(?:\*/|$))|"(?:\\.|[^"\\\r\n])*"|(?<number>(?<!\w)(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?[fFuU]?\b)|(?<keyword>\b(?:return|void|if|else|for|while|in|out|inout|float[2-4]?|int[2-4]?|bool[2-4]?|vec[2-4]|true|false)\b)|(?<delimiter>[{}()\[\]])""",
        RegexOptions.CultureInvariant
    )]
    private partial Regex SourceTokens();

    private sealed class IncludeResolver(
        AssetSourceStore sources,
        IReadOnlyList<AssetSourceMount> mounts,
        AssetPath root,
        UTF8Encoding encoding
    ) : IShaderSourceResolver
    {
        /// <inheritdoc/>
        public ShaderSourceFile ReadInclude(
            string includingFile,
            string include
        ) {
            var owner = new AssetPath(includingFile);
            string normalized = include.Replace('\\', '/');
            string? directory = Path.GetDirectoryName(owner.localPath);
            AssetPath path = normalized.Contains("::", StringComparison.Ordinal)
                             ? new AssetPath(normalized)
                             : new AssetPath(owner.source, string.IsNullOrEmpty(directory) ? normalized : $"{directory}/{normalized}");
            AssetSourceMount? origin = mounts.FirstOrDefault(mount => mount.id == root.source);
            AssetSourceMount? mount = mounts.FirstOrDefault(candidate => candidate.id == path.source);
            if (mount is null || origin is null
                || (root.source != path.source && root.source != new AssetSourceID()
                    && (path.source == new AssetSourceID() || !origin.dependencySourceIDs.Contains(path.source)))
            ) {
                throw new IOException($"Shader include '{path}' is outside the source's declared mounts.");
            }
            ReadOnlySpan<byte> bytes = sources.Read(path).bytes;
            if (bytes.StartsWith(Encoding.UTF8.Preamble))
            {
                bytes = bytes[Encoding.UTF8.Preamble.Length..];
            }
            return new ShaderSourceFile(path.ToString(), encoding.GetString(bytes));
        }
    }
}
