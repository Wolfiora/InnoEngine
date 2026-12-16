namespace Inno.Runtime.Contracts;

/// <summary>
/// Runs an application service explicitly constructed and registered by the composition root.
/// </summary>
/// <remarks>
/// Host callbacks follow the application frame. They have no fixed simulation step or implicit scene.
/// Services start in registration order and cannot resolve other modules.
/// Release shared resources during OnStop after all sessions have stopped.
/// </remarks>
public abstract class HostModule : EngineModule;
