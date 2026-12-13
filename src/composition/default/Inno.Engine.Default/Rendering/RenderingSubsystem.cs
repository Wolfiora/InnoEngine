using Inno.Rendering.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal sealed class RenderingSubsystem
{
    internal RuntimeSubsystemBinding Create(RenderRuntime context) => new RuntimeSubsystemBinding<RenderRuntime>(_ => context);
}
