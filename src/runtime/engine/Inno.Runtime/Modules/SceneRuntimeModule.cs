using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Runtime;

[RuntimeModule("inno.runtime.scene")]
internal sealed class SceneRuntimeModule : RuntimeModule
{
    private SceneWorld m_scenes = null!;

    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context) => m_scenes = context.backends.Get<SceneWorld>();

    /// <summary>
    /// Advances non-editor scene systems by one deterministic interval.
    /// </summary>
    /// <param name="context">
    /// The immutable fixed-step state.
    /// </param>
    protected override void OnFixedUpdate(RuntimeContext context)
    {
        if (!context.isEditMode)
        {
            m_scenes.FixedUpdate(context.fixedFrame.deltaTime);
        }
    }

    /// <summary>
    /// Advances non-editor scene systems on the scaled variable clock.
    /// </summary>
    /// <param name="context">
    /// The immutable variable-frame state.
    /// </param>
    protected override void OnUpdate(RuntimeContext context)
    {
        if (!context.isEditMode && !context.frame.isPaused)
        {
            m_scenes.Update(context.frame.deltaTime);
        }
    }

    /// <summary>
    /// Advances non-editor scene systems that depend on completed variable simulation.
    /// </summary>
    /// <param name="context">
    /// The immutable variable-frame state.
    /// </param>
    protected override void OnLateUpdate(RuntimeContext context)
    {
        if (!context.isEditMode && !context.frame.isPaused)
        {
            m_scenes.LateUpdate(context.frame.deltaTime);
        }
    }
}
