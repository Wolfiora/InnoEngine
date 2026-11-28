using Inno.Animation.Runtime;
using Inno.Core.Diagnostics;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal static class AnimationSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(owner =>
        {
            DiagnosticReporter reporter = owner.resources.Own(
                owner.diagnostics.CreateReporter(
                    new DiagnosticSource($"inno.animation.bindings.{owner.identities.domainID}", "Animation")
                )
            );
            AnimationBindingRuntime bindings = owner.resources.Own(new AnimationBindingRuntime(owner.types, reporter));
            return new AnimationRuntime(owner.events, bindings);
        });
}
