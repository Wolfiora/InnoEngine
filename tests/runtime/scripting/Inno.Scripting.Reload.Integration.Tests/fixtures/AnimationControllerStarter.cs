using Inno.Animation;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Scripting.Reload.Integration.Tests;

/// <summary>
/// Starts a controller through the Runtime Scripting facade and restarts it when <see cref="restarts"/> changes.
/// </summary>
internal sealed class AnimationControllerStarter : GameBehavior
{
    private AnimationPlaybackHandle m_handle;

    [SerializableProperty]
    public AnimationAsset? controller { get; set; }

    [SerializableProperty]
    public int restarts { get; set; }

    [SerializableProperty]
    public int started { get; set; } = -1;

    protected override void Update()
    {
        if (controller is null || started == restarts)
        {
            return;
        }
        if (m_handle.isValid)
        {
            _ = Inno.Animation.Animation.Stop(m_handle);
        }
        m_handle = Inno.Animation.Animation.Play(controller, new AnimationTarget(gameObject.identity));
        started = restarts;
    }
}
