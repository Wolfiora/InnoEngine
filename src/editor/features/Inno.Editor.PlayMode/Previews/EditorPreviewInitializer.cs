using System;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;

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

    /// <summary>
    /// Resolves preview initializers in one host without retaining instances or types across generations.
    /// </summary>
    public sealed class Resolver
    {
        private readonly EngineHost m_engine;

        /// <summary>
        /// Creates a resolver that borrows the receiving host for its lifetime.
        /// </summary>
        /// <param name="engine">
        /// The host owning the preview sessions.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// The host is null.
        /// </exception>
        public Resolver(EngineHost engine)
        {
            ArgumentNullException.ThrowIfNull(engine);
            m_engine = engine;
        }

        /// <summary>
        /// Runs one initializer on the owner thread in the candidate's execution scope before activation.
        /// </summary>
        /// <param name="scene">
        /// The unloaded scene copy belonging to the host.
        /// </param>
        /// <param name="initializer">
        /// The stable identity of a constructible <see cref="EditorPreviewInitializer"/>.
        /// </param>
        /// <param name="initialState">
        /// Opaque state borrowed for this call.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// The scene is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// The current generation cannot construct the requested initializer.
        /// </exception>
        /// <remarks>
        /// Initializer exceptions propagate to the caller, which must retire the failed candidate.
        /// </remarks>
        public void Apply(
            GameScene scene,
            Guid initializer,
            ReadOnlyMemory<byte> initialState
        ) {
            ArgumentNullException.ThrowIfNull(scene);

            using IDisposable operation = m_engine.types.AcquireOperation("initialize an isolated preview");
            var reference = new TypeRef(initializer);
            TypeCacheSnapshot types = m_engine.types.current;
            if (!m_engine.types.TryResolve(reference, out Type? type)
                || !typeof(EditorPreviewInitializer).IsAssignableFrom(type)
                || !types.CanCreateInstance(reference)
            ) {
                throw new ArgumentException(
                    $"The type '{initializer}' must be a constructible EditorPreviewInitializer.",
                    nameof(initializer)
                );
            }

            EditorPreviewInitializer instance = (EditorPreviewInitializer)types.CreateInstance(type);
            instance.Initialize(scene, initialState);
        }
    }
}
