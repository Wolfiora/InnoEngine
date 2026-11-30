using Inno.Rendering.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal static class RenderingSubsystem
{
    internal static RuntimeSubsystemBinding Create(RenderRuntime context) => RuntimeSubsystemBinding.For(_ => context);
}
