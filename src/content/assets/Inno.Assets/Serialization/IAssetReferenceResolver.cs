using System;
using System.IO;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.References;

namespace Inno.Assets;

/// <summary>
/// Resolves persistent asset references against one isolated asset database generation.
/// </summary>
public interface IAssetReferenceResolver : IReferenceResolver
{
    /// <summary>
    /// Identifies persistent asset references in a resolver catalog.
    /// </summary>
    const string KIND_ID = "inno.reference.asset";

    /// <summary>
    /// Gets the stable open protocol identifier for persistent asset references.
    /// </summary>
    ReferenceKindID IReferenceResolver.kindID => new ReferenceKindID(IAssetReferenceResolver.KIND_ID);

    /// <summary>
    /// Resolves one serialized asset reference to the canonical object owned by this resolver.
    /// </summary>
    /// <param name="persistentID">
    /// The persistent asset identity encoded in the reference.
    /// </param>
    /// <param name="stableTypeID">
    /// The stable concrete asset type identity encoded in the reference.
    /// </param>
    /// <param name="lastKnownPath">
    /// The optional logical path retained for diagnostics and authoring recovery.
    /// </param>
    /// <param name="expectedType">
    /// The declared property type that the resolved object must satisfy.
    /// </param>
    /// <param name="propertyPath">
    /// The serialization property path used when reporting resolution failures.
    /// </param>
    /// <returns>
    /// The canonical compatible asset owned by this resolver's generation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the reference cannot be resolved to a compatible asset.
    /// </exception>
    AssetObject Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    );

    /// <summary>
    /// Resolves a backend-neutral reference descriptor through this asset generation.
    /// </summary>
    /// <param name="descriptor">
    /// Persistent target intent whose kind must be <see cref="KIND_ID"/>.
    /// </param>
    /// <returns>
    /// A resolved runtime identity, an unassigned result, or a preserved missing result.
    /// </returns>
    /// <exception cref="RetirementPendingException">
    /// The asset owner is not quiescent; this barrier must propagate instead of becoming a Missing reference.
    /// </exception>
    ReferenceResolution IReferenceResolver.Resolve(ReferenceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.kindID != new ReferenceKindID(IAssetReferenceResolver.KIND_ID))
        {
            return new ReferenceResolution(
                descriptor,
                ReferenceResolutionState.Invalid,
                diagnostic: $"Asset resolver cannot process reference kind '{descriptor.kindID}'."
            );
        }
        if (descriptor.isUnassigned)
        {
            return new ReferenceResolution(descriptor, ReferenceResolutionState.Unassigned);
        }
        try
        {
            AssetObject asset = Resolve(
                descriptor.targetPersistentID,
                descriptor.expectedStableTypeID,
                descriptor.lastKnownPath ?? string.Empty,
                typeof(AssetObject),
                "$reference"
            );
            if (asset.identity.persistentID != descriptor.targetPersistentID)
            {
                return new ReferenceResolution(
                    descriptor,
                    ReferenceResolutionState.Invalid,
                    diagnostic: "The asset resolver returned a different persistent identity."
                );
            }
            if (asset.isMissing)
            {
                return new ReferenceResolution(
                    descriptor,
                    ReferenceResolutionState.Missing,
                    diagnostic: $"Asset '{descriptor.targetPersistentID:D}' is unavailable in the current generation."
                );
            }
            if (asset.identity.runtimeIdentity is not RuntimeIdentity runtimeIdentity)
            {
                return new ReferenceResolution(
                    descriptor,
                    ReferenceResolutionState.Invalid,
                    diagnostic: $"Asset '{descriptor.targetPersistentID:D}' is not registered in a runtime identity domain."
                );
            }
            return new ReferenceResolution(descriptor, ReferenceResolutionState.Resolved, runtimeIdentity);
        }
        catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException)
        {
            return new ReferenceResolution(descriptor, ReferenceResolutionState.Missing, diagnostic: exception.Message);
        }
    }
}
