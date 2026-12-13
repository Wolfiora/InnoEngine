using System;
using System.Collections.Generic;
using Inno.Testing.Processes;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

internal sealed class NativeWindowTestHost
{
    private static readonly IReadOnlyDictionary<string, Action> CONTRACTS = new Dictionary<string, Action>
    {
        ["BgfxProcessLifetimeTests.RetiredDeviceCannotReleaseOrUseItsSuccessor"] = () => new BgfxProcessLifetimeTests()
            .RetiredDeviceCannotReleaseOrUseItsSuccessor(),
        ["BgfxProcessLifetimeTests.SingleThreadedRuntimeCannotRestartWithEitherThreadingPolicy"] = () => new BgfxProcessLifetimeTests()
            .SingleThreadedRuntimeCannotRestartWithEitherThreadingPolicy(),
        ["BgfxProcessLifetimeTests.RejectedRendererWithoutASurfaceDoesNotChangeNativeThreadingMode"] = () => new BgfxProcessLifetimeTests()
            .RejectedRendererWithoutASurfaceDoesNotChangeNativeThreadingMode(),
        ["BgfxProcessLifetimeTests.ExplicitWindowlessMetalClearsAndReadsAnOffscreenTexture"] = () =>
        {
            if (OperatingSystem.IsMacOS())
            {
                new BgfxProcessLifetimeTests().ExplicitWindowlessMetalClearsAndReadsAnOffscreenTexture();
            }
        },
        ["BgfxShutdownTests.CancellationWaitsForNativeReadbackRetirement"] = () => new BgfxShutdownTests()
            .CancellationWaitsForNativeReadbackRetirement(),
        ["BgfxShutdownTests.ShutdownAfterAnOffscreenGraphReleasesTheProcessOwner"] = () => new BgfxShutdownTests()
            .ShutdownAfterAnOffscreenGraphReleasesTheProcessOwner(),
        ["BgfxSurfaceRetirementTests.MultiThreadedSurfaceAcknowledgesDestructionAfterTheFollowingSubmission"] = () => new BgfxSurfaceRetirementTests()
            .MultiThreadedSurfaceAcknowledgesDestructionAfterTheFollowingSubmission(),
        ["BgfxSurfaceRetirementTests.InlineSurfaceUsesTheSameConservativeAcknowledgment"] = () => new BgfxSurfaceRetirementTests()
            .InlineSurfaceUsesTheSameConservativeAcknowledgment(),
        ["BgfxSurfaceRetirementTests.InvalidIntegrationFailsBeforeTakingTheProcessOwner"] = () => new BgfxSurfaceRetirementTests()
            .InvalidIntegrationFailsBeforeTakingTheProcessOwner()
    };

    private static readonly NativeContractHost HOST = new(typeof(NativeWindowTestHost).Assembly.Location, CONTRACTS);

    private NativeWindowTestHost() {}

    internal static bool RunIfRequired(string contract) => HOST.RunIfRequired(contract);

    private static int Main(string[] arguments) => ExecutionRenderingTests.TryRunWorker(arguments) ? 0 : HOST.Execute(arguments);
}
