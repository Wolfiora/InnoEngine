using System.Collections.Generic;
using Inno.Core.Jobs;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting;

internal sealed class EditorJobStatistics(ScriptWorkerBudget workers)
{
    private readonly List<EditorStatistic> m_snapshot = [];
    private float m_nextSample;
    private float m_nextProcessSample;
    private JobProcessStatistics m_usage;

    internal void Publish(EditorContext context)
    {
        float time = context.frame.totalTime;
        if (time >= m_nextSample)
        {
            m_nextSample = time + 0.25f;
            m_snapshot.Clear();
            CaptureCompute(JobResourceManager.instance.GetComputeStatistics());
            CaptureWorkers(workers.GetStatistics());
            if (time >= m_nextProcessSample)
            {
                m_nextProcessSample = time + 1f;
                m_usage = JobResourceManager.instance.GetProcessStatistics();
            }
            string counts = $"{m_usage.processes} processes · {m_usage.threads} threads · {m_usage.pending} starting";
            string usage = $"{m_usage.residentBytes / 1048576d:F1} MiB · {m_usage.cpuTime.TotalSeconds:F1} s CPU";
            if (m_usage.unavailable > 0) usage += $" · {m_usage.unavailable} unavailable";
            Add("entry", "Editor and owned children", "Operating system", counts);
            Add("entry", "Editor and owned children", "Live processes", usage);
        }
        context.statistics.Publish(m_snapshot);
    }

    private void CaptureCompute(JobComputeStatistics compute)
    {
        string total = Format(compute.inUse, compute.capacity, compute.peak, compute.queued, compute.rejected);
        Add("compute", "Compute slots", "Editor and Compiler", total);
        foreach (JobComputeRoleStatistics role in compute.roles)
        {
            string value = Format(role.inUse, role.capacity, role.peak, role.queued, role.rejected, role.waitReason);
            Add("compute", "Compute slots", role.role, value);
        }
    }

    private void CaptureWorkers(ScriptWorkerBudgetStatistics budget)
    {
        string total = Format(budget.inUse, budget.capacity, budget.peak, budget.queued, budget.rejected);
        Add("workers", "Script worker slots", "Project", total);
        AddWorker(budget.authoring);
        AddWorker(budget.execution);
    }

    private void AddWorker(ScriptWorkerRoleStatistics role)
    {
        string value = Format(role.inUse, role.capacity, role.peak, role.queued, role.rejected, role.waitReason);
        Add("workers", "Script worker slots", role.role, value);
    }

    private void Add(
        string group,
        string title,
        string label,
        string value
    ) {
        var id = new EditorStatisticID($"inno.jobs.{group}.{label}");
        var groupID = new EditorStatisticGroupID($"inno.jobs.{group}");
        m_snapshot.Add(new EditorStatistic(id, groupID, title, label, value, order: m_snapshot.Count));
    }

    private string Format(
        int inUse,
        int capacity,
        int peak,
        int queued,
        long rejected,
        string reason = ""
    ) {
        string wait = reason.Length == 0 ? string.Empty : $" ({reason})";
        return $"{inUse}/{capacity} in use · peak {peak} · queued {queued}{wait} · rejected {rejected}";
    }
}
