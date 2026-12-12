using System;

namespace Inno.Runtime;

/// <summary>
/// Defines a transition for a serialized property value. Concrete providers use a stable type identity
/// and supply a public parameterless constructor for discovery.
/// </summary>
public abstract class AnimationPropertyTransition
{
    /// <summary>
    /// Gets the exact declared property type accepted by this transition.
    /// </summary>
    public abstract Type valueType { get; }

    /// <summary>
    /// Gets the transition name shown in the editor.
    /// </summary>
    public abstract string label { get; }

    /// <summary>
    /// Applies a normalized, curve-adjusted progress to the segment endpoints.
    /// </summary>
    /// <param name="left">
    /// The outgoing key's value.
    /// </param>
    /// <param name="right">
    /// The incoming key's value.
    /// </param>
    /// <param name="progress">
    /// Progress evaluated against the authored curve.
    /// </param>
    /// <returns>
    /// The value to assign to the property.
    /// </returns>
    public abstract object? Evaluate(
        object? left,
        object? right,
        float progress
    );
}

/// <summary>
/// Adapts the untyped playback contract to a strongly typed property transition.
/// </summary>
/// <typeparam name="T">
/// The exact declared property type.
/// </typeparam>
public abstract class AnimationPropertyTransition<T> : AnimationPropertyTransition
{
    /// <inheritdoc/>
    public override Type valueType => typeof(T);

    /// <inheritdoc/>
    public override object? Evaluate(
        object? left,
        object? right,
        float progress
    ) => EvaluateValue((T)left!, (T)right!, progress);

    /// <summary>
    /// Interpolates the typed endpoints with the authored progress.
    /// </summary>
    /// <param name="left">
    /// The outgoing value.
    /// </param>
    /// <param name="right">
    /// The incoming value.
    /// </param>
    /// <param name="progress">
    /// Progress evaluated against the authored curve.
    /// </param>
    /// <returns>
    /// The value to assign to the property.
    /// </returns>
    protected abstract T EvaluateValue(
        T left,
        T right,
        float progress
    );
}
