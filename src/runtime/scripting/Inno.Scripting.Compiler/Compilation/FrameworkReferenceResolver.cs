using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Inno.Scripting.Compiler;

internal sealed class FrameworkReferenceResolver
{
    private readonly object m_sync = new();
    private ScriptCompilationEnvironment? m_environment;
    private FileStamp[]? m_stamps;

    internal ScriptCompilationEnvironment Resolve(
        ScriptCompilationInputs inputs,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileStamp[] stamps = inputs.frameworkReferences.Select(FileStamp.Read).ToArray();
            if (m_environment is { } cached && ReferenceEquals(cached.inputs, inputs)
                && m_stamps!.AsSpan().SequenceEqual(stamps)
            ) {
                return cached;
            }
            ScriptCompilationEnvironment environment = Capture(inputs, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!stamps.SequenceEqual(inputs.frameworkReferences.Select(FileStamp.Read)))
            {
                throw new IOException("The selected SDK reference files changed during script reference preparation.");
            }
            m_environment = environment;
            m_stamps = stamps;
            return environment;
        }
    }

    private static ScriptCompilationEnvironment Capture(
        ScriptCompilationInputs inputs,
        CancellationToken cancellationToken
    ) {
        List<MetadataReference> references = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string identity in new[]
                 {
                     ScriptCompilationEnvironment.TARGET_FRAMEWORK,
                     ScriptCompilationEnvironment.LANGUAGE_VERSION,
                     typeof(CSharpCompilation).Module.ModuleVersionId.ToString("N"),
                     typeof(FrameworkReferenceResolver).Module.ModuleVersionId.ToString("N"),
                     inputs.sdkIdentity,
                     string.Join(";", inputs.predefinedSymbols)
                 }
        ) {
            hash.AppendData(Encoding.UTF8.GetBytes(identity));
            hash.AppendData([0]);
        }
        foreach (string path in inputs.frameworkReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            hash.AppendData([0]);
            byte[] image = File.ReadAllBytes(path);
            hash.AppendData(SHA256.HashData(image));
            references.Add(
                MetadataReference.CreateFromImage(ImmutableCollectionsMarshal.AsImmutableArray(image), filePath: path)
            );
            names.Add(Path.GetFileNameWithoutExtension(path));
        }
        return new ScriptCompilationEnvironment(
            references.AsReadOnly(),
            names,
            Convert.ToHexStringLower(hash.GetHashAndReset()),
            inputs
        );
    }

    private readonly record struct FileStamp(
        long length,
        DateTime modified,
        DateTime created
    ) {
        internal static FileStamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
    }
}
