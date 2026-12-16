namespace Inno.Animation.Runtime;

/// <summary>
/// Limits simultaneous animation playbacks.
/// </summary>
/// <param name="maxPlaybacks">
/// Positive playback capacity.
/// </param>
public sealed record AnimationRuntimeOptions(int maxPlaybacks = 16_384);
