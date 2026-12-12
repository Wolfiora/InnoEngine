using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Contributes independently addressable children to an asset imported by another producer.
/// </summary>
public abstract class AssetChildContributor
{
    internal AssetChildContributor() {}

    /// <summary>
    /// Creates fresh defaults for this contributor's private source settings.
    /// </summary>
    /// <returns>
    /// A detached settings value with a stable type identity, or null for a contributor without settings.
    /// </returns>
    public virtual ISerializable? CreateSettings() => null;

    internal abstract Type parentType { get; }

    internal abstract ValueTask ContributeInternalAsync(
        AssetChildContext context,
        IAssetChildWriter children,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// Contributes child assets to imports whose primary type implements the specified asset type.
/// </summary>
/// <typeparam name="TParent">
/// The primary asset type accepted by this contributor.
/// </typeparam>
public abstract class AssetChildContributor<TParent> : AssetChildContributor
    where TParent : AssetObject
{
    internal sealed override Type parentType => typeof(TParent);

    /// <summary>
    /// Stages children using the source and outputs of the current primary import.
    /// </summary>
    /// <param name="context">
    /// Generation-scoped inputs that must not be retained after completion.
    /// </param>
    /// <param name="children">
    /// Output writer owned by this contribution and valid only during the call.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation of the enclosing import.
    /// </param>
    /// <returns>
    /// An operation that completes once all children have been staged.
    /// </returns>
    protected abstract ValueTask ContributeAsync(
        AssetChildContext context,
        IAssetChildWriter children,
        CancellationToken cancellationToken
    );

    internal sealed override ValueTask ContributeInternalAsync(
        AssetChildContext context,
        IAssetChildWriter children,
        CancellationToken cancellationToken
    ) => ContributeAsync(context, children, cancellationToken);
}
