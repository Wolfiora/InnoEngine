using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Registers a <see cref="RuntimeModule"/> for each runtime session with a matching backend.
/// </summary>
/// <param name="id">
/// The stable identifier used for ordering and dependencies within this owner.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RuntimeModuleAttribute(string id) : EngineModuleAttribute(id);
