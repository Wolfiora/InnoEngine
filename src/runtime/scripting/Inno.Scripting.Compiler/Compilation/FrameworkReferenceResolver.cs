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
    private IReadOnlyList<string>? m_hashes;
    private string? m_target;

    internal ScriptCompilationEnvironment Resolve(
        ScriptCompilationManifest manifest,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScriptCompilationInputs inputs = manifest.Capture(cancellationToken);
            if (manifest.references.Count > 2048 || !manifest.references.SequenceEqual(inputs.frameworkReferences)
                || manifest.hashes.Count != manifest.references.Count
            ) {
                throw new InvalidDataException("The framework manifest is incomplete, unordered or oversized.");
            }
            if (m_environment is { } cached && m_target == manifest.target
                && cached.inputs.sdkIdentity == inputs.sdkIdentity
                && cached.inputs.configurationIdentity == inputs.configurationIdentity
                && cached.inputs.frameworkReferences.SequenceEqual(inputs.frameworkReferences)
                && cached.inputs.predefinedSymbols.SequenceEqual(inputs.predefinedSymbols)
                && m_hashes!.SequenceEqual(manifest.hashes)
            ) {
                return cached;
            }
            ScriptCompilationEnvironment environment = Capture(inputs, manifest, cancellationToken);
            m_environment = environment;
            m_target = manifest.target;
            m_hashes = manifest.hashes;
            return environment;
        }
    }

    private static ScriptCompilationEnvironment Capture(
        ScriptCompilationInputs inputs,
        ScriptCompilationManifest manifest,
        CancellationToken cancellationToken
    ) {
        long total = 0;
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
                     manifest.target,
                     inputs.configurationIdentity,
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
            total += new FileInfo(path).Length;
            if (total > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("Framework metadata exceeds the workspace budget.");
            }
            byte[] image = File.ReadAllBytes(path);
            byte[] digest = SHA256.HashData(image);
            if (Convert.ToHexString(digest) != manifest.hashes[references.Count])
            {
                throw new IOException($"SDK reference '{path}' changed after selection.");
            }
            hash.AppendData(digest);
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
}
