using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Registers a <see cref="HostModule"/> for each engine host.
/// </summary>
/// <param name="id">
/// The stable identifier used for ordering and dependencies within this owner.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class HostModuleAttribute(string id) : EngineModuleAttribute(id);
