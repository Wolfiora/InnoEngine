using System.ComponentModel.Design;
using Inno.Runtime.Contracts;

namespace Inno.Input.Runtime;

/// <summary>
/// Owns the input connections for an application. Each route has an independent capture cursor and text focus.
/// </summary>
public sealed class InputHostModule : HostModule
{
    private readonly InputConnections m_connections = new();

    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
        => context.backends.Get<IServiceContainer>().AddService(typeof(InputConnections), m_connections);

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        context.backends.Get<IServiceContainer>().RemoveService(typeof(InputConnections));
        m_connections.Close();
    }
}
