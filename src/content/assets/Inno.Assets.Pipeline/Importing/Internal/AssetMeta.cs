using System;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline;

internal sealed class AssetMeta : ISerializable
{
    [SerializableProperty]
    internal Guid persistentId { get; set; }

    [SerializableProperty]
    internal string relativePath { get; set; } = string.Empty;

    [SerializableProperty]
    internal string sourceHash { get; set; } = string.Empty;

    [SerializableProperty]
    internal long sourceLength { get; set; } = -1;

    [SerializableProperty]
    internal long sourceLastWriteUtcTicks { get; set; }

    [SerializableProperty]
    internal long sourceCreationTimeUtcTicks { get; set; }

    [SerializableProperty]
    internal string importerId { get; set; } = string.Empty;

    [SerializableProperty]
    internal int deploymentScope { get; set; } = (int)AssetDeploymentScope.Runtime;

    [SerializableProperty]
    internal Guid stableAssetTypeId { get; set; }

    [SerializableProperty]
    internal Guid parentPersistentId { get; set; }

    [SerializableProperty]
    internal string childProducerId { get; set; } = string.Empty;

    [SerializableProperty]
    internal Guid childLocalId { get; set; }

    [SerializableProperty]
    internal string childDisplayName { get; set; } = string.Empty;

    [SerializableProperty]
    internal string childIconId { get; set; } = string.Empty;

    [SerializableProperty]
    internal byte[] assetStateBytes { get; set; } = [];

    [SerializableProperty]
    internal AssetDependencyData[] runtimeDependencies { get; set; } = [];

    [SerializableProperty]
    internal AssetImportDependencyData[] importDependencies { get; set; } = [];

    [SerializableProperty]
    internal int importStatus { get; set; } = (int)AssetImportStatus.Pending;

    [SerializableProperty]
    internal string importerImplementationFingerprint { get; set; } = string.Empty;

    [SerializableProperty]
    internal string importerSettingsHash { get; set; } = string.Empty;

    [SerializableProperty]
    internal string artifactKey { get; set; } = string.Empty;

    [SerializableProperty]
    internal string lastSuccessfulArtifactKey { get; set; } = string.Empty;

    [SerializableProperty]
    internal string[] diagnostics { get; set; } = [];

    [SerializableProperty]
    internal bool isDirectory { get; set; }

    [SerializableProperty]
    internal bool isTombstone { get; set; }

    internal AssetMeta AsMissingChild()
    {
        AssetMeta missing = (AssetMeta)MemberwiseClone();
        missing.isTombstone = true;
        missing.importStatus = (int)AssetImportStatus.Missing;
        missing.diagnostics = [$"Child '{childDisplayName}' is no longer published."];
        missing.artifactKey = string.Empty;
        return missing;
    }
}
