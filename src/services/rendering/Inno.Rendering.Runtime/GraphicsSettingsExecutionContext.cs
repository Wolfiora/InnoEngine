using System;
using Inno.Core.Execution;
using Inno.Extensibility.Types;

namespace Inno.Rendering.Runtime;

[StableTypeID("0f145d08-b261-54bf-92aa-5ee6605d819e")]
internal static class GraphicsSettingsExecutionContext
{
    internal static GraphicsSettingsState current
        => currentOrNull
           ?? throw new InvalidOperationException("No rendering runtime is bound to the current execution context.");

    internal static GraphicsSettingsState? currentOrNull
        => ExecutionBindingManager.instance.TryGet<BindingKey, GraphicsSettingsState>(out GraphicsSettingsState? state) ? state : null;

    internal static IDisposable Enter(GraphicsSettingsState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return ExecutionBindingManager.instance.Enter<BindingKey, GraphicsSettingsState>(state);
    }

    private sealed class BindingKey;
}
