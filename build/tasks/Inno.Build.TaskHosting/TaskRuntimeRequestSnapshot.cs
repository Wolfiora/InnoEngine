using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

internal sealed record TaskRuntimeRequestSnapshot(
    string key,
    bool needsRestore,
    IReadOnlyDictionary<string, string> inputs,
    IReadOnlyList<string> declarations,
    IReadOnlyList<TaskRuntimeRestoreRequest> restoreRequests
) {
    // Only an actual compilation needs a content baseline. Generators can rewrite files with
    // identical bytes, so a new revision during compilation needs a content comparison.
    internal IReadOnlyDictionary<string, string> CaptureContent(
        string project,
        CancellationToken cancellationToken
    ) {
        var reader = new FileRevisionReader(project);
        var content = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string path, string revision) in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream file = File.OpenRead(path);
            if (reader.Read(path) != revision)
            {
                throw new IOException("Task input changed during content capture: " + path);
            }
            content.Add(path, Convert.ToHexString(SHA256.HashData(file)));
        }
        reader.Verify();
        return content;
    }

    internal bool MatchesCompilation(
        TaskRuntimeRequestSnapshot current,
        IReadOnlyDictionary<string, string> content,
        string project,
        CancellationToken cancellationToken
    ) {
        if (current.needsRestore || !declarations.SequenceEqual(current.declarations)
            || !inputs.Keys.SequenceEqual(current.inputs.Keys, StringComparer.Ordinal)
        ) {
            return false;
        }
        var reader = new FileRevisionReader(project);
        foreach ((string path, string revision) in current.inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (inputs[path] == revision)
            {
                continue;
            }
            using FileStream file = File.OpenRead(path);
            if (reader.Read(path) != revision || Convert.ToHexString(SHA256.HashData(file)) != content[path])
            {
                return false;
            }
        }
        reader.Verify();
        return true;
    }

    internal string DescribeChanges(TaskRuntimeRequestSnapshot current)
    {
        string[] changed = inputs.Keys.Union(current.inputs.Keys, StringComparer.Ordinal)
            .Where(path => (
                !inputs.TryGetValue(path, out string? planned)
                || !current.inputs.TryGetValue(path, out string? actual) || planned != actual
            ))
            .Take(8)
            .ToArray();
        if (changed.Length > 0)
        {
            return "Changed files: " + string.Join("; ", changed);
        }
        return "Changed declarations: " + string.Join(
            "; ",
            declarations.Except(current.declarations)
                .Concat(current.declarations.Except(declarations))
                .Take(8)
        );
    }
}

internal sealed record TaskRuntimeRestoreRequest(
    string project,
    IReadOnlyDictionary<string, string> properties,
    IReadOnlyList<string> removedProperties
);
