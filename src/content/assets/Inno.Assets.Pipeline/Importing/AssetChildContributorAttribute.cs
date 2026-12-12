using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Registers an automatically discovered child contributor under a stable producer identity.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AssetChildContributorAttribute : Attribute
{
    /// <summary>
    /// Declares a contributor's persistent producer identity.
    /// </summary>
    /// <param name="id">
    /// A globally unique, namespaced contributor ID independent of its managed type name.
    /// </param>
    public AssetChildContributorAttribute(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        this.id = id.Trim();
    }

    /// <summary>
    /// Gets the contributor's stable producer identity.
    /// </summary>
    public string id { get; }
}
