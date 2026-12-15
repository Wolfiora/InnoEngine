namespace Inno.Adapter.Presentation;

/// <summary>
/// Identifies the last image transferred to one presentation output without borrowing its resources.
/// </summary>
/// <param name="output">
/// The session and logical viewport that received the image.
/// </param>
/// <param name="workerGeneration">
/// The producer generation within the session.
/// </param>
/// <param name="resourceEpoch">
/// The output resource generation within this producer, advanced on replacement.
/// </param>
/// <param name="sequence">
/// The image sequence within this producer and output, independent of simulation time.
/// </param>
/// <param name="pixelWidth">
/// The transferred image width in physical pixels.
/// </param>
/// <param name="pixelHeight">
/// The transferred image height in physical pixels.
/// </param>
/// <param name="transfer">
/// The accepted image transfer profile for this output.
/// </param>
public readonly record struct PresentationFrame(
    PresentationOutputAddress output,
    long workerGeneration,
    ulong resourceEpoch,
    ulong sequence,
    int pixelWidth,
    int pixelHeight,
    PresentationTransfer transfer
);
