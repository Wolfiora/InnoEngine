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
    Action<ISegment>? commit = null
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
    ) {
        if (commit is not null)
        {
            commit(completionSegment);
        }
        else
        {
            textArea.Document.Replace(completionSegment, Text);
        }
    }
}
