using System;
using Inno.Core.Execution;

namespace Inno.Scene;

internal sealed class SceneReferenceBindings
{
    internal bool TryGetCurrent(out SceneReferenceScope? references)
        => ExecutionBindingManager.instance.TryGet<SceneReferenceScope.BindingKey, SceneReferenceScope>(out references);

    internal IDisposable Suspend() => ExecutionBindingManager.instance.Suspend<SceneReferenceScope.BindingKey, SceneReferenceScope>();
}
