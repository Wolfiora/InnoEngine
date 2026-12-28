using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;

namespace Inno.Scripting.Reload;

/// <summary>
/// Limits one Editor to one Authoring worker, one Execution worker and one shared replacement.
/// Pass the same instance to both roles. A retiring process holds its place until confirmed exit.
/// </summary>
public sealed class ScriptWorkerBudget
{
    private const int ROLE_LIMIT = 2;
    private const int PROJECT_LIMIT = 3;

    private readonly object m_sync = new();
    private readonly Role m_authoring = new("Authoring");
    private readonly Role m_execution = new("Execution");
    private readonly SemaphoreSlim m_project = new(PROJECT_LIMIT, PROJECT_LIMIT);
    private readonly object m_admissionGroup = new();
    private int m_peak;

    /// <summary>
    /// Captures the current use of the project's worker slots and pending replacement requests.
    /// </summary>
    /// <returns>
    /// A consistent snapshot of both roles. Workers retain their slots until retirement confirms exit.
    /// </returns>
    public ScriptWorkerBudgetStatistics GetStatistics()
    {
        lock (m_sync)
        {
            int inUse = m_authoring.inUse + m_execution.inUse;
            ScriptWorkerRoleStatistics authoring = m_authoring.GetStatistics(inUse);
            ScriptWorkerRoleStatistics execution = m_execution.GetStatistics(inUse);
            return new ScriptWorkerBudgetStatistics(
                PROJECT_LIMIT,
                inUse,
                m_peak,
                authoring.queued + execution.queued,
                authoring.rejected + execution.rejected,
                authoring,
                execution
            );
        }
    }

    /// <summary>
    /// Declares that process admission must not depend on the exit of the project's live workers.
    /// </summary>
    /// <returns>
    /// A scope to dispose when the operation completes.
    /// </returns>
    public IDisposable RetainForProcessAdmission() => JobResourceManager.instance.RetainProcessGroupForAdmission(m_admissionGroup);

    internal object admissionGroup => m_admissionGroup;
    internal int authoringCount => ROLE_LIMIT - m_authoring.slots.CurrentCount;

    internal ValueTask<IDisposable> ReserveAuthoringAsync(CancellationToken cancellationToken)
        => ReserveAsync(m_authoring, cancellationToken);

    internal ValueTask<IDisposable> ReserveExecutionAsync(CancellationToken cancellationToken)
        => ReserveAsync(m_execution, cancellationToken);

    internal bool TryReserveExecution([NotNullWhen(true)] out IDisposable? claim)
    {
        claim = null;
        if (!m_execution.slots.Wait(0))
        {
            return false;
        }
        if (!m_project.Wait(0))
        {
            m_execution.slots.Release();
            return false;
        }
        lock (m_sync)
        {
            m_execution.inUse++;
            m_execution.peak = Math.Max(m_execution.peak, m_execution.inUse);
            m_peak = Math.Max(m_peak, m_authoring.inUse + m_execution.inUse);
        }
        claim = new Claim(this, m_execution);
        return true;
    }

    private async ValueTask<IDisposable> ReserveAsync(
        Role role,
        CancellationToken cancellationToken
    ) {
        lock (m_sync)
        {
            role.queued++;
        }
        bool reserved = false;
        try
        {
            // A third request from either role must leave the other role's first place available.
            await role.slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            reserved = true;
            await m_project.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (m_sync)
            {
                role.queued--;
                role.rejected++;
                if (reserved) role.slots.Release();
            }
            throw;
        }

        lock (m_sync)
        {
            role.queued--;
            role.inUse++;
            role.peak = Math.Max(role.peak, role.inUse);
            m_peak = Math.Max(m_peak, m_authoring.inUse + m_execution.inUse);
        }
        return new Claim(this, role);
    }

    private void Release(Role role)
    {
        lock (m_sync)
        {
            role.inUse--;
            m_project.Release();
            role.slots.Release();
        }
    }

    private sealed class Role(string name)
    {
        internal SemaphoreSlim slots { get; } = new(ROLE_LIMIT, ROLE_LIMIT);
        internal int queued { get; set; }
        internal int inUse { get; set; }
        internal int peak { get; set; }
        internal long rejected { get; set; }

        internal ScriptWorkerRoleStatistics GetStatistics(int projectUse)
        {
            string reason = GetWaitReason(projectUse);
            return new ScriptWorkerRoleStatistics(name, ROLE_LIMIT, inUse, peak, queued, rejected, reason);
        }

        private string GetWaitReason(int projectUse)
        {
            if (queued == 0) return string.Empty;
            if (inUse == ROLE_LIMIT) return "Role capacity";

            return projectUse == PROJECT_LIMIT ? "Shared replacement" : "Worker admission";
        }
    }

    private sealed class Claim(
        ScriptWorkerBudget owner,
        Role role
    ) : IDisposable
    {
        private ScriptWorkerBudget? m_owner = owner;

        /// <inheritdoc/>
        public void Dispose() => Interlocked.Exchange(ref m_owner, null)?.Release(role);
    }
}
