using System.Collections.Generic;
using System.Threading.Tasks;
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
    private Task<JobProcessStatistics>? m_pending;
    private JobProcessStatistics? m_usage;

    internal void Publish(EditorContext context)
    {
        float time = context.frame.totalTime;
        if (time >= m_nextSample)
        {
            m_nextSample = time + 0.25f;
            m_snapshot.Clear();
            CaptureCompute(JobResourceManager.instance.GetComputeStatistics());
            CaptureWorkers(workers.GetStatistics());
            if (m_pending is { IsCompleted: true } sample)
            {
                m_pending = null;
                m_usage = sample.GetAwaiter().GetResult();
            }
            if (m_pending is null && time >= m_nextProcessSample)
            {
                m_nextProcessSample = time + 1f;
                // Capture only the process owner. No editor or reload state crosses the thread boundary.
                JobResourceManager jobs = JobResourceManager.instance;
                m_pending = jobs.RunAsync(jobs.GetProcessStatistics);
            }
            if (m_usage is { } current)
            {
                string counts = $"{current.processes} processes · {current.threads} threads · {current.pending} starting";
                string usage = $"{current.residentBytes / 1048576d:F1} MiB · {current.cpuTime.TotalSeconds:F1} s CPU";
                if (current.unavailable > 0) usage += $" · {current.unavailable} unavailable";
                Add("entry", "Editor and owned children", "Operating system", counts);
                Add("entry", "Editor and owned children", "Live processes", usage);
            }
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
