using Inno.Core.Diagnostics;
using Inno.Runtime.Contracts;

namespace Inno.Animation.Runtime;

/// <summary>
/// Creates session-owned animation runtimes for the composition host.
/// </summary>
public sealed class AnimationRuntimeFactory
{
    /// <summary>
    /// Binds playback and its type-catalog-driven output to the receiving runtime session.
    /// </summary>
    /// <returns>
    /// A binding whose playback, providers and diagnostics retire with the session.
    /// </returns>
    public RuntimeSubsystemBinding CreateBinding()
        => new RuntimeSubsystemBinding<AnimationRuntime>(static owner =>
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
