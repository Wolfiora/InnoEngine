using System;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Api;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Initializes an isolated scene copy using a plugin-defined neutral state payload.
/// </summary>
/// <remarks>
/// Declare a stable type identity and a public parameterless constructor. Discovery uses the existing type
/// catalog. Initialization runs on the preview owner thread inside its RuntimeSession execution scope,
/// before scene activation and its first tick. The candidate is not loaded yet: mutate its ordinary members,
/// but do not load it, retain it, start unowned work or use APIs requiring a loaded scene.
/// Exceptions reject this candidate without stopping previously published previews.
/// </remarks>
public abstract class EditorPreviewInitializer
{
    /// <summary>
    /// Runs one initializer in the receiving host's current type generation before activation.
    /// </summary>
    /// <param name="engine">
    /// The host that owns the candidate scene.
    /// </param>
    /// <param name="scene">
    /// The unloaded candidate in the current preview execution scope.
    /// </param>
    /// <param name="initializer">
    /// Stable identity of a constructible preview initializer.
    /// </param>
    /// <param name="initialState">
    /// Opaque state borrowed for this call.
    /// </param>
    [ScriptingApiIgnore]
    public static void Apply(
        EngineHost engine,
        GameScene scene,
        Guid initializer,
        ReadOnlyMemory<byte> initialState
    ) {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(scene);
        using IDisposable operation = engine.types.AcquireOperation("initialize an isolated preview");
        var reference = new TypeRef(initializer);
        TypeCacheSnapshot types = engine.types.current;
        if (!engine.types.TryResolve(reference, out Type? type)
            || !typeof(EditorPreviewInitializer).IsAssignableFrom(type) || !types.CanCreateInstance(reference)
        ) {
            throw new ArgumentException("The initializer must be a constructible EditorPreviewInitializer.", nameof(initializer));
        }
        EditorPreviewInitializer instance = (EditorPreviewInitializer)types.CreateInstance(type);
        instance.Initialize(scene, initialState);
    }

    /// <summary>
    /// Applies initial values to the preview's ordinary GameObject, Component and GameSystem instances.
    /// </summary>
    /// <param name="scene">
    /// The isolated copy; it belongs to the preview and must not be retained.
    /// </param>
    /// <param name="initialState">
    /// Borrowed state bytes valid for this synchronous callback only.
    /// </param>
    protected abstract void Initialize(
        GameScene scene,
        ReadOnlyMemory<byte> initialState
    );
}
