using System;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class CodeCompletionItem(
    EditorTextSymbol symbol,
    Func<string, Control?> createDocumentation,
    string? replacement = null
) : ICompletionData
{
    /// <inheritdoc/>
    public IImage? Image => null;

    /// <inheritdoc/>
    public string Text => symbol.name;

    /// <inheritdoc/>
    public object Content => symbol.name;

    /// <inheritdoc/>
    public object? Description => createDocumentation(symbol.description);

    /// <inheritdoc/>
    public double Priority => 0;

    /// <inheritdoc/>
    public void Complete(
        TextArea textArea,
        ISegment completionSegment,
        EventArgs insertionRequestEventArgs
    ) => textArea.Document.Replace(completionSegment, replacement ?? Text);
}
