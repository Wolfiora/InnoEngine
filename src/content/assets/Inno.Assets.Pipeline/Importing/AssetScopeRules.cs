using System;
using System.IO;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Defines the shared filename and visibility rules for scoped assets.
/// </summary>
public static class AssetScopeRules
{
    /// <summary>
    /// Returns the minimum required scope from the marker before the final extension.
    /// </summary>
    /// <param name="path">
    /// The source-local or mounted asset path.
    /// </param>
    /// <returns>
    /// The scope declared by the filename, or <see cref="AssetDeploymentScope.Runtime"/> when unmarked.
    /// </returns>
    public static AssetDeploymentScope ReadPathScope(AssetPath path)
    {
        ReadOnlySpan<char> extension = Path.GetExtension(path.localPath.AsSpan());
        if (extension.IsEmpty)
        {
            return AssetDeploymentScope.Runtime;
        }
        ReadOnlySpan<char> name = Path.GetFileNameWithoutExtension(path.localPath.AsSpan());
        if (name.EndsWith(".tests", StringComparison.OrdinalIgnoreCase)
            || (name.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
                && extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        ) {
            return AssetDeploymentScope.Tests;
        }
        return name.EndsWith(".editor", StringComparison.OrdinalIgnoreCase)
               ? AssetDeploymentScope.AuthoringOnly
               : AssetDeploymentScope.Runtime;
    }

    /// <summary>
    /// Determines whether an owner may hold a serialized reference to a target asset.
    /// </summary>
    /// <param name="owner">
    /// The effective deployment scope of the reference owner.
    /// </param>
    /// <param name="target">
    /// The effective deployment scope of the referenced asset.
    /// </param>
    /// <returns>
    /// True when the target is available wherever the owner may execute.
    /// </returns>
    public static bool CanReference(
        AssetDeploymentScope owner,
        AssetDeploymentScope target
    ) => owner switch
    {
        AssetDeploymentScope.Runtime => target == AssetDeploymentScope.Runtime,
        AssetDeploymentScope.AuthoringOnly => target is AssetDeploymentScope.Runtime or AssetDeploymentScope.AuthoringOnly,
        AssetDeploymentScope.Tests => target is AssetDeploymentScope.Runtime
                                      or AssetDeploymentScope.AuthoringOnly
                                      or AssetDeploymentScope.Tests,
        _ => false
    };

    internal static AssetDeploymentScope GetEffectiveScope(
        AssetPath path,
        AssetDeploymentScope declared
    ) {
        AssetDeploymentScope filename = ReadPathScope(path);
        return CanReference(declared, filename) ? declared : filename;
    }
}
