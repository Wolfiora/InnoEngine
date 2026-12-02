using System;
using Inno.Core.Identity;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationTransportProbe : IdentityObject
{
    internal const string C_CREATE = "tests/automation-create-probe";
    internal const string C_INCREMENT = "tests/automation-increment-probe";
    internal const string C_COUNT = "tests/automation-probe-count";
    private const string C_HISTORY = "tests/automation-probe-history";
    private const byte C_CREATION = 0;
    private const byte C_INCREMENTED_VALUE = 1;

    private int m_creations;
    private int m_value;

    private EditorActionResult Apply(
        EditorActionContext context,
        byte counter
    ) {
        var change = new EditorHistoryChange(C_HISTORY, EditorHistoryPayload.FromBytes([counter]));
        EditorHistoryResult applied = context.history.Execute("Advance transport probe", change);
        return applied.succeeded
               ? EditorActionResult.Success(EditorObjectReference.Capture(this))
               : EditorActionResult.Failure(EditorActionStatus.Failed, applied.message);
    }

    [EditorAction(C_CREATE, transactional = true, description = "Records a probe creation and returns its wire target.")]
    internal sealed class CreateAction(AutomationTransportProbe probe) : EditorAction
    {
        /// <inheritdoc/>
        protected override EditorActionResult Execute(EditorActionContext context) => probe.Apply(context, C_CREATION);
    }

    [EditorAction(C_INCREMENT, transactional = true, description = "Advances the target probe's editable counter.")]
    internal sealed class IncrementAction(AutomationTransportProbe probe) : EditorAction<AutomationTransportProbe>
    {
        /// <inheritdoc/>
        protected override EditorActionResult Execute(EditorActionContext<AutomationTransportProbe> context)
            => probe.Apply(context, C_INCREMENTED_VALUE);
    }

    [EditorQuery(C_COUNT, description = "Reads creation count without a target, or the referenced probe's editable counter.")]
    internal sealed class CountQuery(AutomationTransportProbe probe) : EditorQuery<int>
    {
        /// <inheritdoc/>
        protected override int Capture(EditorQueryContext context)
        {
            if (context.targets.Count == 0)
            {
                return probe.m_creations;
            }
            return context.target == EditorObjectReference.Capture(probe)
                   ? probe.m_value
                   : throw new ArgumentException("Unknown transport probe target.");
        }
    }

    [EditorHistoryHandler(C_HISTORY)]
    internal sealed class HistoryHandler(AutomationTransportProbe probe) : EditorHistoryHandler
    {
        /// <inheritdoc/>
        protected override void Validate(EditorHistoryChange change)
        {
            byte[] payload = change.payload.ReadBytes();
            if (payload.Length != 1 || payload[0] is not (C_CREATION or C_INCREMENTED_VALUE))
            {
                throw new ArgumentException("Invalid transport probe history.");
            }
        }

        /// <inheritdoc/>
        protected override EditorHistoryAvailability Query(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) => EditorHistoryAvailability.Available();

        /// <inheritdoc/>
        protected override EditorHistoryResult Apply(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) {
            int delta = direction == EditorHistoryDirection.Redo ? 1 : -1;
            if (change.payload.ReadBytes()[0] == C_CREATION)
            {
                probe.m_creations += delta;
            }
            else
            {
                probe.m_value += delta;
            }
            return EditorHistoryResult.Success();
        }
    }
}
