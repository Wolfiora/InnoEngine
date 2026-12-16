using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.following-update", order = -199)]
public sealed class FollowingUpdateModule : EditorModule
{
    public static int updateCount;

    protected override void OnStart(EditorContext context) => context.modules.Get<UpdateBarrierModule>();

    protected override void OnUpdate(EditorContext context) => updateCount++;
}
