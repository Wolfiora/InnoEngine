using Inno.Rendering.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal sealed class RenderingSubsystem
{
    internal RuntimeModuleRegistration Create(RenderRuntime context) => RuntimeModuleRegistration.For(_ => context);
}
