using System.ComponentModel.Design;
using Inno.Runtime.Contracts;

namespace Inno.Audio.Runtime;

/// <summary>
/// Shares one output device across the connected sessions. The last disconnect closes it.
/// Replacement prepares every mixer before retiring the current output.
/// </summary>
public sealed class AudioHostModule : HostModule
{
    private readonly AudioOutput m_output = new();

    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
        => context.backends.Get<IServiceContainer>().AddService(typeof(AudioOutput), m_output);

    /// <inheritdoc/>
    protected override void OnBeginFrame(RuntimeContext context) => m_output.BeginFrame();

    /// <inheritdoc/>
    protected override void OnEndFrame(RuntimeContext context) => m_output.EndFrame();

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        context.backends.Get<IServiceContainer>().RemoveService(typeof(AudioOutput));
        m_output.Stop();
    }
}
