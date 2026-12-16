using System;
using Inno.Core.Serialization;
using Inno.Scene.Components;
using Inno.Scripting.Api;

namespace Inno.Scene;

/// <summary>
/// Base type for data and optional lifecycle callbacks attached to a <see cref="GameObject"/>.
/// </summary>
[ScriptingAttachableType("GameBehavior")]
public abstract class GameBehavior : EngineObject, ISerializable, ISceneLifecycleObject
{
    private GameObject? m_gameObject;
    private bool m_enabled = true;

    /// <summary>
    /// Gets the owning game object.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the component is detached or destroyed.
    /// </exception>
    public GameObject gameObject
        => m_gameObject is not null && !isDestroyed
           ? m_gameObject
           : throw new InvalidOperationException($"GameBehavior '{GetType().FullName}' is detached or destroyed.");

    /// <summary>
    /// Gets the owning game object's transform.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the component is detached or destroyed.
    /// </exception>
    public Transform transform => gameObject.transform;

    /// <summary>
    /// Gets or sets whether this component participates in scene lifecycle and frame updates.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when attempting to disable the mandatory <see cref="Transform"/>.
    /// </exception>
    /// <remarks>
    /// Changing this value while the component belongs to a loaded scene immediately reconciles
    /// <see cref="OnEnable"/> and <see cref="OnDisable"/> against hierarchy activation.
    /// </remarks>
    [SerializableProperty(PropertyVisibility.Hide)]
    public bool enabled
    {
        get => m_enabled;
        set
        {
            if (this is Transform && !value)
            {
                throw new InvalidOperationException("The mandatory Transform cannot be disabled.");
            }
            bool next = value && this is not MissingGameBehavior;
            if (m_enabled == next)
            {
                return;
            }
            m_enabled = next;
            GameObject? owner = ownerOrNull;
            if (owner is { isRuntimeValid: true })
            {
                owner.scene.NotifyGameBehaviorActivationChanged(this);
            }
        }
    }

    /// <summary>
    /// Gets whether this component is enabled and active in its owning hierarchy.
    /// </summary>
    public bool isActiveAndEnabled => !isDestroyed && ownerOrNull is { activeInHierarchy: true } && m_enabled;

    bool ISceneLifecycleObject.lifecycleAwakeCalled
    {
        get => lifecycleAwakeCalled;
        set => lifecycleAwakeCalled = value;
    }

    bool ISceneLifecycleObject.lifecycleStartCalled
    {
        get => lifecycleStartCalled;
        set => lifecycleStartCalled = value;
    }

    bool ISceneLifecycleObject.lifecycleDestroyCalled
    {
        get => lifecycleDestroyCalled;
        set => lifecycleDestroyCalled = value;
    }

    bool ISceneLifecycleObject.lifecycleIsActive => isActiveAndEnabled;
    bool ISceneLifecycleObject.lifecycleIsDestroyed => isDestroyed;

    bool ISceneLifecycleObject.lifecycleWasEnabled
    {
        get => lifecycleWasEnabled;
        set => lifecycleWasEnabled = value;
    }

    void ISceneLifecycleObject.DispatchAwake() => Awake();

    void ISceneLifecycleObject.DispatchStart() => Start();

    void ISceneLifecycleObject.DispatchEnable() => OnEnable();

    void ISceneLifecycleObject.DispatchDisable() => OnDisable();

    void ISceneLifecycleObject.DispatchDestroy() => OnDestroy();

    internal GameObject? ownerOrNull => m_gameObject;
    internal bool lifecycleAwakeCalled { get; set; }
    internal bool lifecycleStartCalled { get; set; }
    internal bool lifecycleWasEnabled { get; set; }
    internal bool lifecycleDestroyCalled { get; set; }
    internal GameBehaviorLifecyclePhase lifecyclePhases { get; set; }

    /// <summary>
    /// Restores this component to its default state when it is added or explicitly reset.
    /// </summary>
    protected virtual void Reset() {}

    /// <summary>
    /// Called once before this behavior first becomes active.
    /// </summary>
    protected virtual void Awake() {}

    /// <summary>
    /// Called once immediately before the first update of this behavior.
    /// </summary>
    protected virtual void Start() {}

    /// <summary>
    /// Called when this component becomes active and enabled.
    /// </summary>
    protected virtual void OnEnable() {}

    /// <summary>
    /// Called when this component stops being active and enabled.
    /// </summary>
    protected virtual void OnDisable() {}

    /// <summary>
    /// Called during the variable-rate update stage. Use <c>Time.deltaTime</c> for frame timing.
    /// </summary>
    protected virtual void Update() {}

    /// <summary>
    /// Called during the fixed-rate update stage. Use <c>Time.fixedDeltaTime</c> for step timing.
    /// </summary>
    protected virtual void FixedUpdate() {}

    /// <summary>
    /// Called during the late update stage. Use <c>Time.deltaTime</c> for frame timing.
    /// </summary>
    protected virtual void LateUpdate() {}

    /// <summary>
    /// Called immediately before this behavior is detached and destroyed.
    /// </summary>
    protected virtual void OnDestroy() {}

    internal void Attach(GameObject owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (m_gameObject is not null)
        {
            throw new InvalidOperationException($"GameBehavior '{GetType().FullName}' is already attached.");
        }
        m_gameObject = owner;
    }

    internal void Detach()
    {
        m_gameObject = null;
        MarkDestroyed();
    }

    internal void DispatchReset() => Reset();

    internal void DispatchStart() => Start();

    internal void DispatchUpdate() => Update();

    internal void DispatchFixedUpdate() => FixedUpdate();

    internal void DispatchLateUpdate() => LateUpdate();
}
