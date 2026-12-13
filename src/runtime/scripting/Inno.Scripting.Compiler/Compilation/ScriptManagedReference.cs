using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;

namespace Inno.Scripting.Compiler;

internal sealed record ScriptManagedReference(
    string name,
    string sourcePath,
    string fingerprint,
    ImmutableArray<byte> image,
    Machine machine,
    IReadOnlyList<string> assemblyReferences
) {
    internal MetadataReference CreateReference() => MetadataReference.CreateFromImage(image, filePath: sourcePath);

    internal void ValidateTarget(
        ScriptAssemblyScope scope,
        string runtimeIdentifier
    ) {
        bool matches = machine == Machine.I386
                       || (machine == Machine.Amd64 && runtimeIdentifier.EndsWith("-x64", StringComparison.Ordinal))
                       || (machine == Machine.Arm64 && runtimeIdentifier.EndsWith("-arm64", StringComparison.Ordinal));
        if (!matches)
        {
            throw new InvalidDataException(
                $"Managed reference '{sourcePath}' targets {machine}, which is incompatible with '{runtimeIdentifier}'."
            );
        }
        if (scope == ScriptAssemblyScope.Runtime && assemblyReferences.Prepend(name).Any(IsEditorAssembly))
        {
            throw new InvalidDataException($"Runtime managed reference '{sourcePath}' uses an Editor presentation assembly.");
        }
    }

    private bool IsEditorAssembly(string name)
        => name.StartsWith("Inno.Editor.", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Avalonia", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("Avalonia.", StringComparison.OrdinalIgnoreCase);
}
