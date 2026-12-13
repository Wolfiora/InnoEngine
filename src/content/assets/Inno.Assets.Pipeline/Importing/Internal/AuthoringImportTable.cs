using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Extensibility.Reload;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

internal sealed class AuthoringImportTable
{
    private volatile Snapshot m_active = new(0);

    internal Snapshot active => m_active;

    internal IGenerationChange Prepare(
        IEnumerable<AuthoringImporter> declarations,
        IAuthoringImportSource source,
        AssetImporterRegistry.Snapshot builtins
    ) {
        Snapshot previous = m_active;
        var candidate = new Snapshot(checked(previous.generation + 1));
        foreach (AuthoringImporter declaration in declarations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.id);
            var proxy = new Proxy(declaration, source);
            proxy.BindImporterID(declaration.id);
            if (builtins.byID.ContainsKey(declaration.id) || !candidate.byID.TryAdd(declaration.id, proxy))
            {
                throw new InvalidOperationException($"Duplicate importer '{declaration.id}'.");
            }
            if (declaration.extensions.Length == 0)
            {
                throw new InvalidOperationException($"No source extension for '{declaration.id}'.");
            }
            foreach (string extension in declaration.extensions)
            {
                if (string.IsNullOrWhiteSpace(extension) || extension[0] != '.' || extension.Length < 2
                    || builtins.byExtension.ContainsKey(extension) || !candidate.byExtension.TryAdd(extension, proxy)
                ) {
                    throw new InvalidOperationException($"Invalid or duplicate source extension '{extension}'.");
                }
            }
        }
        return new Change(this, previous, candidate);
    }

    internal sealed class Snapshot(long generation)
    {
        internal long generation { get; } = generation;
        internal Dictionary<string, AssetImporter> byID { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, AssetImporter> byExtension { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Change(
        AuthoringImportTable owner,
        Snapshot previous,
        Snapshot candidate
    ) : IGenerationChange
    {
        /// <inheritdoc/>
        public void PrepareForActivation()
        {
            if (owner.active != previous)
            {
                throw new InvalidOperationException("The staged importer generation is stale.");
            }
        }

        /// <inheritdoc/>
        public void Apply() => owner.m_active = candidate;

        /// <inheritdoc/>
        public void Complete() {}

        /// <inheritdoc/>
        public void RollbackStructure()
        {
            if (owner.active == candidate)
            {
                owner.m_active = previous;
            }
        }

        /// <inheritdoc/>
        public void RestorePreviousState() {}
    }

    private sealed class Proxy(
        AuthoringImporter declaration,
        IAuthoringImportSource source
    ) : AssetImporter<BinaryAsset>
    {
        /// <inheritdoc/>
        public override IReadOnlyList<string> supportedExtensions => declaration.extensions;

        /// <inheritdoc/>
        protected override async ValueTask ImportAsync(
            AssetImportContext context,
            AssetImportWriter<BinaryAsset> output,
            CancellationToken cancellationToken
        ) {
            var input = new AuthoringSource(context.persistentID, context.assetPath.ToString(), context.sourceBytes.ToArray());
            byte[] bytes = await source.ImportAsync(importerID, input, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            output.SetAsset(new BinaryAsset(bytes.Length));
            await output.WriteArtifactAsync("runtime", bytes, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }
}
