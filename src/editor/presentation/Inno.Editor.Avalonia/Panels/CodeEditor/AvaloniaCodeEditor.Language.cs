using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCodeEditor
{
    private CodeSyntaxColors m_colors = null!;
    private EditorTextAnalysisCache m_analysis = new();
    private string m_languageStatus = string.Empty;
    private CompletionWindow? m_completion;
    private bool m_completionQueued;

    private void InitializeLanguage()
    {
        m_colors = new CodeSyntaxColors(FindBrush);
        Code.TextArea.TextView.LineTransformers.Add(m_colors);
        Code.TextArea.TextEntered += OnCodeTextEntered;
        Code.TextArea.TextView.PointerMoved += OnCodePointerMoved;
        Code.ActualThemeVariantChanged += (
            _,
            _
        ) => Code.TextArea.TextView.Redraw();
    }

    private void OnCodeTextEntered(
        object? sender,
        TextInputEventArgs args
    ) {
        if (args.Text is { Length: 1 } text && (text[0] == '.' || IsIdentifier(text[0])))
        {
            QueueCompletion();
        }
    }

    private void QueueCompletion()
    {
        if (m_completionQueued) return;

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
                ShowCompletion();
            }
        });
    }

    private void RefreshLanguage(EditorTextSnapshot? snapshot)
    {
        try
        {
            if (!m_analysis.Update(m_interactions, snapshot)) return;

            m_colors.analysis = m_analysis.analysis;
            m_languageStatus = m_colors.analysis?.diagnostics.FirstOrDefault() is { } diagnostic
                               ? FormatDiagnostic(diagnostic)
                               : string.Empty;
        }
        catch (Exception exception) when (IsDocumentFailure(exception))
        {
            m_analysis = new EditorTextAnalysisCache();
            m_colors.analysis = null;
            m_languageStatus = exception.Message;
        }
        m_completion?.Close();
        ToolTip.SetTip(Code.TextArea.TextView, null);
        Code.TextArea.TextView.Redraw();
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

        var window = new CompletionWindow(Code.TextArea) { StartOffset = start, EndOffset = offset };
        m_completion = window;
        window.Closed += (
            _,
            _
        ) => m_completion = null;
        foreach (EditorTextSymbol symbol in matching)
        {
            window.CompletionList.CompletionData.Add(new CodeCompletionItem(symbol));
        }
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
            text = diagnostic is not null ? FormatDiagnostic(diagnostic) : FindSymbol(analysis, offset);
        }
        if (!Equals(ToolTip.GetTip(Code.TextArea.TextView), text))
        {
            ToolTip.SetTip(Code.TextArea.TextView, text);
        }
    }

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

    private static bool IsIdentifier(char character) => char.IsLetterOrDigit(character) || character == '_';
}
