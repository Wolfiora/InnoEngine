using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Scripting.Compiler;

internal static class ScriptSourceScope
{
    internal static ScriptAssemblyScope ReadPath(AssetPath path)
        => AssetScopeRules.ReadPathScope(path) switch
    {
        AssetDeploymentScope.AuthoringOnly => ScriptAssemblyScope.Editor,
        AssetDeploymentScope.Tests => ScriptAssemblyScope.Tests,
        _ => ScriptAssemblyScope.Runtime
    };
}
