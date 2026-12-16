namespace Inno.Runtime.Contracts;

/// <summary>
/// Runs once per engine host across its sessions. Declare its ID with <see cref="HostModuleAttribute"/>.
/// </summary>
/// <remarks>
/// Host callbacks follow the application frame. They have no fixed simulation step or implicit scene.
/// Release shared services during OnStop after their session consumers have stopped.
/// </remarks>
public abstract class HostModule : EngineModule;
