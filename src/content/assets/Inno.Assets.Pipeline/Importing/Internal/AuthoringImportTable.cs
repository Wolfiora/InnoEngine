using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

internal sealed class AuthoringImportTable
{
    private volatile Snapshot m_active = new(0);

    internal Snapshot active
    {
        get
        {
            Snapshot current = m_active;
            return current.source?.isAvailable == false ? current.revoked! : current;
        }
    }

    internal IGenerationChange Prepare(
        IEnumerable<AuthoringImporter> declarations,
        IAuthoringImportSource source,
        AssetImporterRegistry.Snapshot builtins,
        TypeCatalog types
    ) {
        Snapshot previous = active;
        var candidate = new Snapshot(checked(previous.generation + 1), source);
        foreach (AuthoringImporter declaration in declarations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.id);
            Type target = typeof(BinaryAsset);
            if (declaration.assetTypeID != Guid.Empty)
            {
                target = types.TryResolve(new TypeRef(declaration.assetTypeID), out Type? type) ? type! : typeof(DetachedAsset);
                if (target.IsAbstract || !typeof(AssetObject).IsAssignableFrom(target))
                {
                    throw new InvalidOperationException($"Invalid asset destination for '{declaration.id}'.");
                }
            }
            var proxy = new Proxy(declaration, source, target);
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
        foreach (AuthoringContributor entry in source.contributors)
        {
            if (builtins.byID.ContainsKey(entry.id) || candidate.byID.ContainsKey(entry.id))
            {
                throw new InvalidOperationException($"Child producer '{entry.id}' duplicates an importer.");
            }
        }
        return new Change(this, previous, candidate);
    }

    internal sealed class DetachedAsset : AssetObject
    {
        internal AssetDependency[] dependencies { get; set; } = [];
        internal Guid typeID { get; set; }
        internal byte[] state { get; set; } = [];
    }

    internal sealed class Snapshot(
        long generation,
        IAuthoringImportSource? source = null
    ) {
        internal IAuthoringImportSource? source { get; } = source;
        internal Snapshot? revoked { get; } = source is null ? null : new Snapshot(checked(generation + 1));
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

    internal sealed class Proxy(
        AuthoringImporter declaration,
        IAuthoringImportSource source,
        Type target
    ) : AssetImporter
    {
        /// <inheritdoc/>
        public override Type targetAssetType => target;

        /// <inheritdoc/>
        public override IReadOnlyList<string> supportedExtensions => declaration.extensions;

        internal Guid typeID => declaration.assetTypeID;
        internal string fingerprint => source.fingerprint;

        internal override async ValueTask<AssetImportProduct> ImportInternalAsync(
            AssetImportContext context,
            CancellationToken cancellationToken
        ) {
            var input = new AuthoringSource(context.persistentID, context.assetPath.ToString(), context.sourceBytes.ToArray());
            AuthoringImportResult result = await source.ImportAsync(importerID, input, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.typeID != typeID || !result.outputs.TryGetValue("runtime", out byte[]? runtime))
            {
                throw new InvalidOperationException("The authoring importer returned an invalid runtime product.");
            }
            var writer = new AssetImportWriter<AssetObject>(context, importerID);
            try
            {
                writer.SetAsset(
                    typeID == Guid.Empty
                    ? new BinaryAsset(runtime.Length)
                    : new DetachedAsset { typeID = typeID, state = result.state }
                );
                foreach ((string name, byte[] bytes) in result.outputs)
                {
                    await writer.WriteArtifactAsync(name, bytes, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                return writer.Complete();
            }
            finally
            {
                writer.CloseChildren();
            }
        }

        internal override ValueTask<ReadOnlyMemory<byte>?> ExportInternalAsync(
            AssetExportContext context,
            AssetObject asset,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
    }
}
