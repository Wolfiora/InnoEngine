using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCodeEditor
{
    private readonly DispatcherTimer m_completionIdle = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CodeSyntaxColors m_colors = null!;
    private EditorTextAnalysisCache m_analysis = new();
    private string? m_analysisText;
    private string? m_languageName;
    private string m_languageStatus = string.Empty;
    private CompletionWindow? m_completion;
    private bool m_semanticCompletionOpen;
    private bool m_completionQueued;

    private void InitializeLanguage()
    {
        m_colors = new CodeSyntaxColors(FindBrush);
        Code.TextArea.TextView.LineTransformers.Add(m_colors);
        Code.TextArea.TextView.BackgroundRenderers.Add(new CodeDiagnosticMarks(() => m_colors.analysis, FindBrush));
        Code.Options.HighlightCurrentLine = true;
        Code.TextArea.Caret.PositionChanged += (
            _,
            _
        ) => RefreshBraces();
        Code.TextArea.TextEntered += OnCodeTextEntered;
        m_completionIdle.Tick += (
            _,
            _
        ) => QueueCompletion();
        Code.TextArea.TextView.PointerMoved += OnCodePointerMoved;
        Code.ActualThemeVariantChanged += (
            _,
            _
        ) => ApplyCodeTheme();
    }

    private void ApplyCodeTheme()
    {
        Code.TextArea.SelectionBrush = FindBrush("EditorCodeSelection");
        Code.TextArea.CaretBrush = FindBrush("EditorCodeCaret");
        Code.TextArea.TextView.CurrentLineBackground = FindBrush("EditorCodeCurrentLine");
        Code.TextArea.TextView.Redraw();
    }

    private void OnCodeTextEntered(
        object? sender,
        TextInputEventArgs args
    ) {
        if (args.Text is { Length: 1 } text && (text[0] == '.' || IsIdentifier(text[0])))
        {
            m_completionIdle.Stop();
            if (m_completion is null || text[0] == '.')
            {
                m_completionIdle.Start();
            }
        }
    }

    private void QueueCompletion()
    {
        m_completionIdle.Stop();
        if (m_completionQueued) return;

        m_completionRequest++;
        m_completionQueued = true;
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (!m_completionQueued) return;

            m_completionQueued = false;
            if (!m_disposed && document == m_document && handlesDocumentShortcuts)
            {
                FlushEdit();
                RefreshLanguage(m_snapshot);
                if (m_semantic is { } semantic)
                {
                    _ = ShowSemanticCompletionAsync(semantic, Code.CaretOffset, m_completionRequest);
                }
                else
                {
                    ShowCompletion();
                }
            }
        });
    }

    private void RefreshLanguage(EditorTextSnapshot? snapshot)
    {
        m_languageName = null;
        try
        {
            IEditorTextLanguageProvider? provider = null;
            if (snapshot is not null)
            {
                provider = m_editorTextLanguages.Find(m_interactions, snapshot.languageID, out m_languageName);
            }
            if (snapshot is not null && provider is IEditorTextSemanticLanguage semantic)
            {
                RefreshSemantic(snapshot, semantic);
                return;
            }
            CancelSemantic();
            if (!m_analysis.Update(m_interactions, snapshot) && m_colors.analysis == m_analysis.analysis) return;

            PublishAnalysis(m_analysis.analysis, snapshot?.text);
        }
        catch (Exception exception) when (IsDocumentFailure(exception))
        {
            m_analysis = new EditorTextAnalysisCache();
            m_colors.analysis = null;
            m_analysisText = null;
            m_languageStatus = exception.Message;
        }
    }

    private void PublishAnalysis(
        EditorTextAnalysis? analysis,
        string? text
    ) {
        PublishSemanticAnalysis(analysis, text);
        m_completion?.Close();
        ToolTip.SetTip(Code.TextArea.TextView, null);
    }

    private void PublishSemanticAnalysis(
        EditorTextAnalysis? analysis,
        string? text
    ) {
        m_analysisText = text;
        m_colors.analysis = analysis;
        m_languageStatus = analysis?.diagnostics.FirstOrDefault() is { } diagnostic
                           ? FormatDiagnostic(diagnostic)
                           : string.Empty;
        RefreshBraces();
        Code.TextArea.TextView.Redraw();
        RefreshLanguageStatus();
    }

    private void RefreshBraces()
    {
        (int, int)? match = FindMatchingBraces();
        if (m_colors.matchingBraces != match)
        {
            m_colors.matchingBraces = match;
            Code.TextArea.TextView.Redraw();
        }
    }

    private (int, int)? FindMatchingBraces()
    {
        if (m_syncing || m_colors.analysis is not { } analysis || m_analysisText != m_buffer.Text)
        {
            return null;
        }
        int caret = Code.CaretOffset;
        int index = -1;
        for (int i = 0; i < analysis.spans.Count; i++)
        {
            EditorTextSpan span = analysis.spans[i];
            if (span.style.key != m_editorTextStyles.delimiterStyle.key) continue;
            if (span.range.offset == caret - 1) index = i;
            if (span.range.offset == caret)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return null;

        int offset = analysis.spans[index].range.offset;
        if ((uint)offset >= (uint)m_buffer.TextLength) return null;

        char brace = m_buffer.GetCharAt(offset);
        int direction = "{([".Contains(brace) ? 1 : -1;
        char other = brace switch
        {
            '{' => '}',
            '}' => '{',
            '(' => ')',
            ')' => '(',
            '[' => ']',
            ']' => '[',
            _ => '\0'
        };
        int depth = 1;
        for (int i = index + direction; i >= 0 && i < analysis.spans.Count; i += direction)
        {
            EditorTextSpan span = analysis.spans[i];
            if (span.style.key != m_editorTextStyles.delimiterStyle.key || (uint)span.range.offset >= (uint)m_buffer.TextLength)
            {
                continue;
            }
            char item = m_buffer.GetCharAt(span.range.offset);
            if (item == brace) depth++;
            if (item == other && --depth == 0) return (offset, span.range.offset);
        }
        return null;
    }

    private void ShowCompletion()
    {
        if (Code.IsReadOnly || m_colors.analysis is not { } analysis) return;

        m_completion?.Close();
        int offset = Code.CaretOffset;
        int start = offset;
        while (start > 0 && IsIdentifier(m_buffer.GetCharAt(start - 1)))
        {
            start--;
        }
        string prefix = m_buffer.GetText(start, offset - start);
        EditorTextSymbol[] matching = analysis.symbols
            .Where(symbol => symbol.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(100)
            .ToArray();
        if (matching.Length == 0) return;

        ShowCompletion(start, offset, prefix, matching.Select(symbol => new CodeCompletionItem(symbol, CreateCodeDocumentation)));
    }

    private void ShowCompletion(
        int start,
        int end,
        string prefix,
        System.Collections.Generic.IEnumerable<CodeCompletionItem> items,
        bool semantic = false
    ) {
        var window = new CompletionWindow(Code.TextArea) { StartOffset = start, EndOffset = end };
        window.CompletionList.Classes.Add("code-completion");
        foreach (CodeCompletionItem item in items)
        {
            window.CompletionList.CompletionData.Add(item);
        }
        if (window.CompletionList.CompletionData.Count == 0)
        {
            return;
        }
        m_completion?.Close();
        m_completion = window;
        m_semanticCompletionOpen = semantic;
        window.Closed += (
            _,
            _
        ) =>
        {
            m_completion = null;
            m_semanticCompletionOpen = false;
        };
        window.Show();
        window.CompletionList.SelectItem(prefix);
        window.CompletionList.SelectedItem ??= window.CompletionList.CompletionData[0];
    }

    private void OnCodePointerMoved(
        object? sender,
        PointerEventArgs args
    ) {
        string? text = null;
        if (m_editBase is null && m_colors.analysis is { } analysis
            && Code.GetPositionFromPoint(args.GetPosition(Code)) is TextViewPosition position
        ) {
            int offset = m_buffer.GetOffset(position.Location);
            EditorTextDiagnostic? diagnostic = analysis.diagnostics.FirstOrDefault(item => (
                item.range.offset >= 0 && offset >= item.range.offset
                && offset - item.range.offset < Math.Max(1, item.range.length)
            ));
            if (diagnostic is null && m_semantic is { } semantic)
            {
                RequestSemanticHover(semantic, offset);
                return;
            }
            text = diagnostic is not null ? FormatDiagnostic(diagnostic) : FindSymbol(analysis, offset);
        }
        m_hoverOffset = -1;
        SetCodeHover(text);
    }

    private void SetCodeHover(string? text)
    {
        Control view = Code.TextArea.TextView;
        ToolTip? tip = ToolTip.GetTip(view) as ToolTip;
        if (text is null)
        {
            ToolTip.SetTip(view, null);
        }
        else if (tip is not null)
        {
            if (!Equals(tip.Tag, text))
            {
                tip.Tag = text;
                tip.Content = CreateCodeDocumentation(text);
            }
        }
        else
        {
            ToolTip.SetTip(view, new ToolTip
            {
                Classes = { "code-hover" },
                Tag = text,
                Content = CreateCodeDocumentation(text)
            });
        }
    }

    private Control? CreateCodeDocumentation(string description) => m_documentationCard.Create(description, FindBrush);

    private string? FindSymbol(
        EditorTextAnalysis analysis,
        int offset
    ) {
        int start = offset;
        int end = offset;
        while (start > 0 && IsIdentifier(m_buffer.GetCharAt(start - 1)))
        {
            start--;
        }
        while (end < m_buffer.TextLength && IsIdentifier(m_buffer.GetCharAt(end)))
        {
            end++;
        }
        if (start == end) return null;

        string name = m_buffer.GetText(start, end - start);
        return analysis.symbols.FirstOrDefault(symbol => string.Equals(symbol.name, name, StringComparison.Ordinal))?.description;
    }

    private string FormatDiagnostic(EditorTextDiagnostic diagnostic)
    {
        int offset = diagnostic.range.offset;
        if (offset < 0 || offset > m_buffer.TextLength) return diagnostic.message;

        TextLocation location = m_buffer.GetLocation(offset);
        return $"{location.Line}:{location.Column} · {diagnostic.message}";
    }

    private IBrush? FindBrush(string key)
        => this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : null;

    private bool IsIdentifier(char character) => char.IsLetterOrDigit(character) || character == '_';
}
