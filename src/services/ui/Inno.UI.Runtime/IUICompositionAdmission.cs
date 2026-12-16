namespace Inno.UI.Runtime;

/// <summary>
/// Consumes UI-neutral screen-space composition submissions after world color and before present.
/// </summary>
/// <remarks>
/// Implementations own any GPU resources allocated from submitted frames and must release them when
/// incremental releases or a terminal <see cref="UICompositionRetirement"/> arrive.
/// </remarks>
public interface IUICompositionAdmission
{
    /// <summary>
    /// Admits one versioned UI composition submission for a stable view or output identifier.
    /// </summary>
    /// <param name="submission">
    /// The immutable composition submission describing viewport geometry, scale, tint, and frame deltas.
    /// </param>
    void Submit(UICompositionSubmission submission);

    /// <summary>
    /// Retires one view or output identifier and releases all remaining owned resources.
    /// </summary>
    /// <param name="retirement">
    /// The terminal retirement payload carrying the monotonic version and resource release delta.
    /// </param>
    void Retire(UICompositionRetirement retirement);
}
