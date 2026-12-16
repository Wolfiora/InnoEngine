using Inno.Animation;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Scripting.Reload.Integration.Tests;

/// <summary>
/// Starts one controller and preserves its activation across worker handoff.
/// </summary>
internal sealed class AnimationControllerStarter : GameBehavior
{
    [SerializableProperty]
    public AnimationAsset? controller { get; set; }

    [SerializableProperty]
    public bool started { get; set; }

    protected override void Update()
    {
        if (controller is null || started)
        {
            return;
        }
        _ = Inno.Animation.Animation.Play(controller, new AnimationTarget(gameObject.identity));
        started = true;
    }
}
