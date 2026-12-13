using System;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Editor.PlayMode;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

internal sealed class ProjectTestWorld(
    SceneWorld scenes,
    SerializationRegistry serialization,
    SerializationContext context,
    ulong initialOutput,
    ProjectTestChannel channel
) : IEditorPlayTestWorld
{
    private bool m_started;

    /// <inheritdoc/>
    public GameScene scene { get; } = scenes.loadedScenes.Single();

    /// <inheritdoc/>
    public ulong outputGeneration { get; private set; } = initialOutput;

    /// <inheritdoc/>
    public void Step(int frames)
    {
        if (frames is < 1 or > EditorFrameStep.MAX_FRAMES)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }
        byte[]? setup = m_started ? null : serialization.Serialize(scene, context);
        ProjectTestReply reply = channel.Send(new ProjectTestOperation(frames: frames, setup: setup));
        m_started = true;
        scenes.RefreshPresentation(scene, reply.scene!, serialization, context);
        outputGeneration = reply.outputGeneration;
    }

    /// <inheritdoc/>
    public void Input(EditorRuntimeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        outputGeneration = channel.Send(new ProjectTestOperation(input: input)).outputGeneration;
    }
}
