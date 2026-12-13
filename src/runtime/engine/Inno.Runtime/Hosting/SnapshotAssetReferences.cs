using System;
using System.IO;
using Inno.Assets;
using Inno.Core.Execution;

namespace Inno.Runtime;

internal sealed class SnapshotAssetReferences(IAssetReferenceResolver owner) : IAssetReferenceResolver
{
    /// <inheritdoc/>
    public AssetObject Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        AssetObject value;
        try
        {
            value = owner.Resolve(persistentID, stableTypeID, lastKnownPath, expectedType, propertyPath);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException
            && new RetirementFailure(exception).FindPending() is null
        )
        {
            throw new InvalidDataException($"Snapshot asset '{persistentID}' at '{propertyPath}' could not be resolved.", exception);
        }
        if (value is null || value.isMissing || value.identity.persistentID != persistentID || !expectedType.IsInstanceOfType(value))
        {
            throw new InvalidDataException($"Snapshot asset '{persistentID}' at '{propertyPath}' is missing or incompatible.");
        }
        return value;
    }
}
