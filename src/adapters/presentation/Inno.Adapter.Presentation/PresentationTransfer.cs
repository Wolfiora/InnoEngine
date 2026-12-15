using System;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Describes a single external image offer or the combinations accepted by a receiver.
/// Adapter identifiers are scoped to the transport. No native resource is transferred here.
/// </summary>
/// <param name="adapterID">
/// The nonzero physical adapter identifier observed by this endpoint.
/// </param>
/// <param name="features">
/// The image transport, byte layout and synchronization guarantees.
/// </param>
public readonly record struct PresentationTransfer(
    ulong adapterID,
    PresentationTransferFeatures features
) {
    /// <summary>
    /// Checks the exact producer profile against the receiver before importing its image.
    /// Incomplete offers, unknown features and different adapters cannot be negotiated.
    /// </summary>
    /// <param name="offer">
    /// The producer's selected transfer profile.
    /// </param>
    /// <returns>
    /// True when the receiver can consume and retire the offered image.
    /// </returns>
    public bool Accepts(PresentationTransfer offer)
        => adapterID != 0 && adapterID == offer.adapterID
           && offer.features == PresentationTransferFeatures.SharedRgba8WithTimelineRelease
           && (features & offer.features) == offer.features;
}

/// <summary>
/// Describes external image capabilities without exposing platform handles.
/// </summary>
[Flags]
public enum PresentationTransferFeatures
{
    /// <summary>
    /// No import capability.
    /// </summary>
    None = 0,
    /// <summary>
    /// A shared surface whose lifetime is protected by a transferable lease.
    /// </summary>
    SharedSurface = 1,
    /// <summary>
    /// Four normalized eight-bit channels in red, green, blue, alpha order.
    /// </summary>
    Rgba8Unorm = 2,
    /// <summary>
    /// All producer GPU writes have completed before publication.
    /// </summary>
    ReadyOnPublication = 4,
    /// <summary>
    /// The receiver holds the lease until a GPU timeline signals consumption.
    /// </summary>
    TimelineRelease = 8,
    /// <summary>
    /// A complete shared RGBA image profile ready on receipt and released by timeline.
    /// </summary>
    SharedRgba8WithTimelineRelease = SharedSurface | Rgba8Unorm | ReadyOnPublication | TimelineRelease
}
