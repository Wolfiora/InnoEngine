using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            if (declaration.native && !source.dataTypes.Any(item => item.id == declaration.assetTypeID)
                || declaration.includeSources && !declaration.native
            ) {
                throw new InvalidOperationException($"Invalid native asset declaration '{declaration.id}'.");
            }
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
        var templateIDs = new HashSet<string>(StringComparer.Ordinal);
        var menuPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (AuthoringAssetTemplate template in source.templates)
        {
            if (!templateIDs.Add(template.id) || (template.showInCreateMenu && !menuPaths.Add(template.menuPath)))
            {
                throw new InvalidOperationException($"Duplicate asset creation template '{template.id}' at '{template.menuPath}'.");
            }
            if (!builtins.byExtension.ContainsKey(template.extension)
                && (candidate.byExtension.GetValueOrDefault(template.extension) is not Proxy importer || importer.typeID != template.typeID)
            ) {
                throw new InvalidOperationException($"No compatible importer for asset creation template '{template.id}'.");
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
        private readonly NativeAssetSourceSerialization m_codec = new();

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
            cancellationToken.ThrowIfCancellationRequested();
            DetachedAsset? native = null;
            if (declaration.native)
            {
                native = m_codec.Import<AssetObject>(context.sourceBytes.Span, context.services, out _) as DetachedAsset;
                if (native is null || native.typeID != typeID)
                {
                    throw new InvalidDataException($"Source asset type does not match '{importerID}'.");
                }
                foreach (AssetDependency dependency in native.dependencies)
                {
                    context.DependsOnAsset(dependency);
                }
            }
            AuthoringImportResult result;
            if (native is not null && !declaration.includeSources)
            {
                var outputs = new Dictionary<string, byte[]> { ["runtime"] = context.sourceBytes.ToArray() };
                result = new AuthoringImportResult(typeID, native.state, outputs);
            }
            else
            {
                AuthoringDependency[]? dependencies = native?.dependencies.Select(value => Capture(context, value)).ToArray();
                var input = new AuthoringSource(
                    context.persistentID,
                    context.assetPath.ToString(),
                    context.sourceBytes.ToArray(),
                    dependencies
                );
                result = await source.ImportAsync(importerID, input, cancellationToken).ConfigureAwait(false);
            }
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
                    : new DetachedAsset { typeID = typeID, state = result.state, dependencies = native?.dependencies ?? [] }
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
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            if (declaration.native && asset is DetachedAsset value && value.typeID == typeID)
            {
                return ValueTask.FromResult<ReadOnlyMemory<byte>?>(m_codec.Export(asset, context.services));
            }
            return ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
        }

        private AuthoringDependency Capture(
            AssetImportContext context,
            AssetDependency dependency
        ) {
            AssetObject asset = context.services.references.Resolve(
                dependency.persistentID,
                dependency.type.stableID,
                dependency.lastKnownPath,
                typeof(AssetObject),
                importerID
            );
            if (asset.isMissing || asset.identity.persistentID != dependency.persistentID)
            {
                throw new InvalidDataException($"Missing source dependency '{dependency.lastKnownPath}'.");
            }
            byte[] content = context.ReadSourceBytes(asset.assetPath).ToArray();
            context.DependsOnArtifact(dependency.persistentID);
            byte[] properties = asset is DetachedAsset detached
                                ? detached.state
                                : context.services.CaptureProperties(asset).data.ToArray();
            return new AuthoringDependency(
                dependency.persistentID,
                dependency.type.stableID,
                asset.assetPath.ToString(),
                properties,
                content
            );
        }
    }
}
