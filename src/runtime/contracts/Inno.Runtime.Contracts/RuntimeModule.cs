using System;
using Inno.Scripting.Api;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Owns the state of one world and fixed simulation steps. Declare a stable ID with <see cref="RuntimeModuleAttribute"/>.
/// </summary>
public abstract class RuntimeModule : EngineModule
{
    /// <summary>
    /// Advances one deterministic simulation step.
    /// </summary>
    /// <param name="frame">
    /// The immutable fixed-step state.
    /// </param>
    [ScriptingApiIgnore]
    public void FixedUpdate(RuntimeFixedFrame frame)
    {
        using IDisposable binding = EnterFrameCallback();
        OnFixedUpdate(context.SetFrame(frame));
    }

    /// <summary>
    /// Advances one deterministic fixed step.
    /// </summary>
    /// <param name="context">
    /// The fixed-step timing.
    /// </param>
    protected virtual void OnFixedUpdate(RuntimeContext context) {}
}
