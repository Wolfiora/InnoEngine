namespace Inno.Editor.Scene;

/// <summary>
/// Describes the state of locally published Play property data for an exact target.
/// </summary>
public enum ScenePropertyProjectionState
{
    /// <summary>
    /// An Edit target does not use the Play property projection.
    /// </summary>
    NotApplicable,
    /// <summary>
    /// The target has no read interest yet.
    /// </summary>
    NotRequested,
    /// <summary>
    /// A consumer is waiting for the first worker sample.
    /// </summary>
    Pending,
    /// <summary>
    /// A captured property page is available.
    /// </summary>
    Ready,
    /// <summary>
    /// The worker could not supply a property page.
    /// </summary>
    Unavailable,
    /// <summary>
    /// The exact target does not belong to the current Play generation.
    /// </summary>
    Retired
}
