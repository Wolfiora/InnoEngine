using System.Collections.Generic;

namespace Inno.Editor.Core.Tests;

public sealed class EditorRuntimeProbe
{
    internal List<string> events { get; } = [];
    internal ITestHostService? hostService { get; set; }
    internal int startCount { get; set; }
    internal int stopCount { get; set; }
    internal int stateValue { get; set; }
    internal int restoredStateValue { get; set; }
    internal int configurationAtStart { get; set; }
    internal bool rebuildDuringRestore { get; set; }
    internal bool captureFailure { get; set; }
    internal bool throwOnStart { get; set; }
    internal bool throwOnStop { get; set; }
    internal int pendingStops { get; set; }
    internal bool rebuildDuringStart { get; set; }
    internal int openCount { get; set; }
    internal int closeCount { get; set; }
    internal int pendingCloses { get; set; }
    internal bool throwOnOpen { get; set; }
    internal bool throwOnClose { get; set; }
    internal int attachCount { get; set; }
    internal int detachCount { get; set; }
    internal bool firstAttachPrecededModuleStart { get; set; }
    internal bool throwFromWindowPadding { get; set; }
    internal bool throwOnAttach { get; set; }
    internal bool throwOnDetach { get; set; }
    internal int pendingDetaches { get; set; }
    internal bool block { get; set; }
    internal bool throwWhenRead { get; set; }
    internal int barrierReadCount { get; set; }
    internal int updateCount { get; set; }
    internal bool historyAvailableDuringStop { get; set; }
    internal int observerStops { get; set; }
    internal bool failLateStop { get; set; }
    internal int throwingStops { get; set; }
    internal bool startCycle { get; set; }
}
