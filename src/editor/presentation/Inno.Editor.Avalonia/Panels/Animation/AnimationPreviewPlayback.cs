using System.Diagnostics;
using Inno.Animation;

namespace Inno.Editor.Avalonia;

internal sealed class AnimationPreviewPlayback(AnimationAsset asset)
{
    private AnimationControllerPlayback m_playback = new(asset);
    private long m_timestamp;
    private double m_elapsed;

    internal bool isPlaying => m_timestamp != 0;

    internal AnimationControllerStatus status => m_playback.status;

    internal void Play()
    {
        Stop();
        m_timestamp = Stopwatch.GetTimestamp();
    }

    internal void Stop()
    {
        m_playback = new AnimationControllerPlayback(asset);
        m_timestamp = 0;
        m_elapsed = 0;
    }

    internal void Advance()
    {
        if (isPlaying)
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = Stopwatch.GetElapsedTime(m_timestamp, now).TotalSeconds;
            m_playback.Advance(seconds);
            m_elapsed += seconds;
            m_timestamp = now;
        }
    }

    internal AnimationExtensionSegment Sample(string binding)
        => m_playback.TrySampleExtensionSegment(binding, out AnimationExtensionSegment segment) ? segment : default;

    internal AnimationExtensionSegment SampleMotion(
        AnimationMotion motion,
        string binding
    ) => motion.TrySampleExtensionSegment(binding, m_elapsed, out AnimationExtensionSegment segment) ? segment : default;

    internal void SetParameter(AnimationParameter parameter)
    {
        if (parameter.isFloat)
        {
            _ = m_playback.SetFloat(parameter.id, parameter.defaultFloat);
        }
        else
        {
            _ = m_playback.SetBool(parameter.id, parameter.defaultBool);
        }
    }
}
