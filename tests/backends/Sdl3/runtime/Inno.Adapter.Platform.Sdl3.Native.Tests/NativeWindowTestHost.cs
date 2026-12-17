using System;
using System.Collections.Generic;
using Inno.Testing.Processes;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

internal sealed class NativeWindowTestHost : NativeContractHost
{
    protected override IReadOnlyDictionary<string, Action> contracts { get; } = new Dictionary<string, Action>
    {
        ["TextEntryTests.HostOwnsNativeActivationCaretReplacementAndFocusLoss"] = () => new TextEntryTests().HostOwnsNativeActivationCaretReplacementAndFocusLoss(),
        ["GamepadTests.VirtualConnectionsOwnIndependentNativeHandlesAndOrderedValues"] = () => new GamepadTests().VirtualConnectionsOwnIndependentNativeHandlesAndOrderedValues(),
        ["TextCompositionTests.NativeQueuePreservesCompositionAndMarksItsConfirmKey"] = () => new TextCompositionTests().NativeQueuePreservesCompositionAndMarksItsConfirmKey(),
        ["NativeSurfaceLifetimeTests.DisposedWindowRejectsBorrowingItsNativeSurface"] = () => new NativeSurfaceLifetimeTests()
            .DisposedWindowRejectsBorrowingItsNativeSurface(),
        ["HostIntegrationTests.WrappingFailureDestroysOnlyTheNewlyOwnedWindow"] = () => new HostIntegrationTests()
            .WrappingFailureDestroysOnlyTheNewlyOwnedWindow(),
        ["HostIntegrationTests.SingleWindowCapabilityRejectsCreationBeforeCallingHostAgain"] = () => new HostIntegrationTests()
            .SingleWindowCapabilityRejectsCreationBeforeCallingHostAgain(),
        ["WindowOwnershipTests.ClosingOutOfOrderRetiresOnlyTheOwningApplicationRegistrations"] = () => new WindowOwnershipTests()
            .ClosingOutOfOrderRetiresOnlyTheOwningApplicationRegistrations(),
        ["WindowOwnershipTests.ApplicationDirectoryContainsOnlyCreatedOrAdoptedWindows"] = () => new WindowOwnershipTests()
            .ApplicationDirectoryContainsOnlyCreatedOrAdoptedWindows(),
        ["WindowOwnershipTests.AdoptedWindowIsInvalidatedBeforeItsOriginalOwnerDestroysIt"] = () => new WindowOwnershipTests()
            .AdoptedWindowIsInvalidatedBeforeItsOriginalOwnerDestroysIt(),
        ["WindowOwnershipTests.CrossApplicationReleaseAndCrossThreadCreationAreRejected"] = () => new WindowOwnershipTests()
            .CrossApplicationReleaseAndCrossThreadCreationAreRejected(),
        ["WindowSurfaceTests.OwnedAndBorrowedWrappersUseTheSameHostSurfaceResolution"] = () => new WindowSurfaceTests()
            .OwnedAndBorrowedWrappersUseTheSameHostSurfaceResolution(),
        ["Sdl3WindowOperationsTests.InvalidInputFailsBeforeCreatingAWindow"] = () => new Sdl3WindowOperationsTests()
            .InvalidInputFailsBeforeCreatingAWindow(),
        ["Sdl3WindowOperationsTests.CreationPreservesOptionsAndLeavesRegistrationToTheOwner.False.False"] = () => new Sdl3WindowOperationsTests().CreationPreservesOptionsAndLeavesRegistrationToTheOwner(
            false,
            false
        ),
        ["Sdl3WindowOperationsTests.CreationPreservesOptionsAndLeavesRegistrationToTheOwner.True.True"] = () => new Sdl3WindowOperationsTests().CreationPreservesOptionsAndLeavesRegistrationToTheOwner(
            true,
            true
        )
    };

    internal static bool RunIfRequired(string contract)
        => RunIfRequired(typeof(NativeWindowTestHost).Assembly, contract);

    private static int Main(string[] arguments) => new NativeWindowTestHost().Execute(arguments);
}
