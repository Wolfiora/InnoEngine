using System;

namespace Inno.Animation;

/// <summary>
/// Exposes the current parameter values held by one Animation playback instance.
/// </summary>
public interface IAnimationPlaybackParameters
{
    /// <summary>
    /// Reads a Boolean parameter from this playback instance.
    /// </summary>
    /// <param name="parameter">
    /// The stable parameter identity.
    /// </param>
    /// <param name="value">
    /// Receives the current value.
    /// </param>
    /// <returns>
    /// Whether this playback instance contains the Boolean parameter.
    /// </returns>
    bool TryGetBool(
        Guid parameter,
        out bool value
    );

    /// <summary>
    /// Reads a floating-point parameter from this playback instance.
    /// </summary>
    /// <param name="parameter">
    /// The stable parameter identity.
    /// </param>
    /// <param name="value">
    /// Receives the current value.
    /// </param>
    /// <returns>
    /// Whether this playback instance contains the floating-point parameter.
    /// </returns>
    bool TryGetFloat(
        Guid parameter,
        out float value
    );

    /// <summary>
    /// Updates a Boolean playback parameter.
    /// </summary>
    /// <param name="parameter">
    /// The parameter identity in the document.
    /// </param>
    /// <param name="value">
    /// The new parameter value.
    /// </param>
    /// <returns>
    /// Whether a matching parameter accepted the value.
    /// </returns>
    bool SetBool(
        Guid parameter,
        bool value
    );

    /// <summary>
    /// Updates a floating-point playback parameter.
    /// </summary>
    /// <param name="parameter">
    /// The parameter identity in the document.
    /// </param>
    /// <param name="value">
    /// The new parameter value.
    /// </param>
    /// <returns>
    /// Whether a matching parameter accepted the value.
    /// </returns>
    bool SetFloat(
        Guid parameter,
        float value
    );
}
