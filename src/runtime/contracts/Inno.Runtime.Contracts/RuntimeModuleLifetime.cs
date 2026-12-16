namespace Inno.Runtime.Contracts;

/// <summary>
/// Identifies the exclusive owner that creates and retires a stable engine module.
/// </summary>
public enum RuntimeModuleLifetime
{
    /// <summary>
    /// The module is shared by sessions and retires with the application host.
    /// </summary>
    Host,
    /// <summary>
    /// The module belongs to one isolated Edit, Play or Player session.
    /// </summary>
    Session
}
