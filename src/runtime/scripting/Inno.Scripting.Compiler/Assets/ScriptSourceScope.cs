using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptSourceScope
{
    internal ScriptAssemblyScope ReadPath(AssetPath path)
        => new AssetScopeRules().ReadPathScope(path) switch
    {
        AssetDeploymentScope.AuthoringOnly => ScriptAssemblyScope.Editor,
        AssetDeploymentScope.Tests => ScriptAssemblyScope.Tests,
        _ => ScriptAssemblyScope.Runtime
    };
}
