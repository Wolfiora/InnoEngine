using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides a synchronous query of the active scene's component types for mode resolution.
/// </summary>
public sealed class EditorSceneModeAffinityContext
{
    private Func<Type, bool>? m_contains;

    internal EditorSceneModeAffinityContext(Func<Type, bool> contains)
    {
        m_contains = contains;
    }

    /// <summary>
    /// Checks whether the active scene has a component assignable to the specified type.
    /// </summary>
    /// <typeparam name="TComponent">
    /// The component type or interface to match.
    /// </typeparam>
    /// <returns>
    /// True if the active scene contains a matching component.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The affinity callback has completed.
    /// </exception>
    public bool Contains<TComponent>()
        => (m_contains ?? throw new InvalidOperationException("Scene affinity evaluation has ended."))(typeof(TComponent));

    internal void End() => m_contains = null;
}
