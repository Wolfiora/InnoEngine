using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

internal sealed class AssetChildWriter(string producerID) : IAssetChildWriter
{
    private readonly Dictionary<Guid, AssetChildImport> m_children = [];
    private readonly HashSet<AssetObject> m_assets = new(ReferenceEqualityComparer.Instance);
    private bool m_completed;

    /// <inheritdoc/>
    public void Add<TAsset>(
        Guid localID,
        TAsset asset,
        AssetChildPresentation presentation,
        ReadOnlyMemory<byte> runtimePayload,
        AssetDeploymentScope deploymentScope
    ) where TAsset : AssetObject
    {
        if (m_completed)
        {
            throw new InvalidOperationException("The child output writer is no longer active.");
        }
        if (localID == Guid.Empty)
        {
            throw new ArgumentException("A non-empty persistent local child identity is required.", nameof(localID));
        }
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(presentation.displayName);
        if (!Enum.IsDefined(deploymentScope)
            || (deploymentScope == AssetDeploymentScope.AuthoringOnly && !runtimePayload.IsEmpty)
        ) {
            throw new ArgumentException("The child's deployment scope is invalid for its payload.", nameof(deploymentScope));
        }
        if (m_children.ContainsKey(localID))
        {
            throw new InvalidOperationException($"Producer '{producerID}' declared duplicate child identity '{localID}'.");
        }
        if (!m_assets.Add(asset))
        {
            throw new InvalidOperationException($"Producer '{producerID}' cannot publish the same child object twice.");
        }
        m_children.Add(
            localID,
            new AssetChildImport(producerID, localID, asset, presentation, runtimePayload.ToArray(), deploymentScope)
        );
    }

    internal AssetChildImport[] Complete() => m_children.Values.OrderBy(static child => child.localID).ToArray();

    internal void Close()
    {
        m_completed = true;
        m_children.Clear();
        m_assets.Clear();
    }
}
