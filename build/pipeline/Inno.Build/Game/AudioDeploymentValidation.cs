using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Extensibility.Types;

namespace Inno.Build;

internal sealed class AudioDeploymentValidation
{
    private static readonly Guid CLIP_TYPE = Guid.Parse(typeof(AudioClipAsset).GetCustomAttribute<StableTypeIDAttribute>()!.id);
    private readonly AudioClipMetadataCodec m_metadataCodec = new();

    internal BuildDiagnostic[] Validate(
        AssetPipeline assets,
        IReadOnlyList<AssetRuntimeEntry> entries,
        IEnumerable<string> assemblyPaths,
        string target,
        CancellationToken cancellationToken
    ) {
        HashSet<AudioCodecID>? decoders = null;
        List<BuildDiagnostic> diagnostics = [];
        foreach (AssetRuntimeEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.stableTypeID != CLIP_TYPE)
            {
                continue;
            }
            using ArtifactLease header = assets.AcquireArtifact(entry.persistentID, "runtime");
            if (header.info.key != entry.sourceArtifact)
            {
                throw new InvalidOperationException($"Audio asset '{entry.path}' changed during runtime export.");
            }
            AudioClipMetadata metadata = m_metadataCodec.Decode(header.ReadAllBytes());
            if (!metadata.requiresStreamDecoder)
            {
                continue;
            }
            decoders ??= ReadDecoderDeclarations(assemblyPaths, cancellationToken);
            if (!decoders.Contains(metadata.codec))
            {
                diagnostics.Add(
                    new BuildDiagnostic(
                        BuildDiagnosticSeverity.Error,
                        "INNOBUILD-AUDIO-CODEC",
                        $"Audio asset '{entry.path}' requires stream decoder '{metadata.codec.value}' for '{target}'. "
                        + "Enable a runtime plugin that supplies this decoder."
                    )
                );
            }
        }
        return diagnostics.ToArray();
    }

    private static HashSet<AudioCodecID> ReadDecoderDeclarations(
        IEnumerable<string> assemblyPaths,
        CancellationToken cancellationToken
    ) {
        PortableExecutableReference[] inputs = assemblyPaths
            .Distinct(StringComparer.Ordinal)
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();
        // Bind the string in the decoder attribute against framework metadata. Only deployed assemblies supply decoders.
        string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Inno.Build.AudioDeployment",
            references:
            [
                MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Private.CoreLib.dll")),
                MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")),
                .. inputs
            ],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All)
        );
        var decoders = new HashSet<AudioCodecID>();
        INamedTypeSymbol? decoderType = compilation.GetTypeByMetadataName(typeof(AudioStreamDecoder).FullName!);
        INamedTypeSymbol? decoderAttribute = compilation.GetTypeByMetadataName(typeof(AudioStreamDecoderAttribute).FullName!);
        if (decoderType is null || decoderAttribute is null)
        {
            return decoders;
        }
        foreach (PortableExecutableReference input in inputs)
        {
            if (compilation.GetAssemblyOrModuleSymbol(input) is not IAssemblySymbol assembly)
            {
                continue;
            }
            foreach (INamedTypeSymbol type in EnumerateTypes(assembly.GlobalNamespace))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (type.IsAbstract || type.IsGenericType || type.TypeKind != TypeKind.Class)
                {
                    continue;
                }
                AttributeData? declaration = type.GetAttributes().FirstOrDefault(attribute =>
                    SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, decoderAttribute));
                if (declaration is not null && declaration.ConstructorArguments is [{ Value: string id }]
                    && type.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0)
                    && DerivesFrom(type, decoderType)
                ) {
                    decoders.Add(new AudioCodecID(id));
                }
            }
        }
        return decoders;
    }

    private static bool DerivesFrom(
        INamedTypeSymbol type,
        INamedTypeSymbol contract
    ) {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, contract))
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateTypes(INamespaceOrTypeSymbol container)
    {
        foreach (ISymbol member in container.GetMembers())
        {
            if (member is INamedTypeSymbol type)
            {
                yield return type;
            }
            if (member is INamespaceOrTypeSymbol nested)
            {
                foreach (INamedTypeSymbol child in EnumerateTypes(nested))
                {
                    yield return child;
                }
            }
        }
    }
}
