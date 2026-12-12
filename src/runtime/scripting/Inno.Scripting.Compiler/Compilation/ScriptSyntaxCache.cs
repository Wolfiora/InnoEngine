using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Keeps only original, unbound trees. Each project compiler owns one bounded working set.
/// </summary>
internal sealed class ScriptSyntaxCache
{
    private const int TREE_LIMIT = 16_384;
    private const int CHARACTER_LIMIT = 8 * 1024 * 1024;

    private readonly Dictionary<string, LinkedListNode<Entry>> m_paths = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> m_recent = [];
    private int m_characters;

    internal bool TryGet(
        ScriptSourceInput source,
        CSharpParseOptions options,
        [NotNullWhen(true)] out SyntaxTree? tree
    ) {
        lock (m_paths)
        {
            if (m_paths.TryGetValue(source.sourcePath, out LinkedListNode<Entry>? node)
                && node.Value.tree.Options.Equals(options) && node.Value.text == source.snapshotSource
            ) {
                m_recent.Remove(node);
                m_recent.AddLast(node);
                tree = node.Value.tree;
                return true;
            }
        }
        tree = null;
        return false;
    }

    internal void Store(
        ScriptSourceInput source,
        SyntaxTree tree
    ) {
        int length = source.snapshotSource.Length;
        if (length > CHARACTER_LIMIT)
        {
            return;
        }
        lock (m_paths)
        {
            if (m_paths.Remove(source.sourcePath, out LinkedListNode<Entry>? previous))
            {
                m_recent.Remove(previous);
                m_characters -= previous.Value.text.Length;
            }
            while (m_recent.Count >= TREE_LIMIT || m_characters + length > CHARACTER_LIMIT)
            {
                Entry oldest = m_recent.First!.Value;
                m_recent.RemoveFirst();
                m_paths.Remove(oldest.tree.FilePath);
                m_characters -= oldest.text.Length;
            }
            m_paths.Add(source.sourcePath, m_recent.AddLast(new Entry(source.snapshotSource, tree)));
            m_characters += length;
        }
    }

    private sealed record Entry(
        string text,
        SyntaxTree tree
    );
}
