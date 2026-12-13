using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Reload;

/// <summary>
/// Limits one Editor to one Authoring worker, one Execution worker and one shared replacement.
/// Pass the same instance to both roles. A retiring process holds its place until confirmed exit.
/// </summary>
public sealed class ScriptWorkerBudget
{
    private const int ROLE_LIMIT = 2;
    private const int PROJECT_LIMIT = 3;

    private readonly SemaphoreSlim m_authoring = new(ROLE_LIMIT, ROLE_LIMIT);
    private readonly SemaphoreSlim m_execution = new(ROLE_LIMIT, ROLE_LIMIT);
    private readonly SemaphoreSlim m_project = new(PROJECT_LIMIT, PROJECT_LIMIT);

    internal int authoringCount => ROLE_LIMIT - m_authoring.CurrentCount;

    internal ValueTask<IDisposable> ReserveAuthoringAsync(CancellationToken cancellationToken)
        => ReserveAsync(m_authoring, cancellationToken);

    internal ValueTask<IDisposable> ReserveExecutionAsync(CancellationToken cancellationToken)
        => ReserveAsync(m_execution, cancellationToken);

    private async ValueTask<IDisposable> ReserveAsync(
        SemaphoreSlim role,
        CancellationToken cancellationToken
    ) {
        // A third request from either role must leave the other role's first place available.
        await role.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await m_project.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Claim(m_project, role);
        }
        catch
        {
            role.Release();
            throw;
        }
    }

    private sealed class Claim(
        SemaphoreSlim project,
        SemaphoreSlim role
    ) : IDisposable
    {
        private SemaphoreSlim? m_project = project;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref m_project, null) is { } reservation)
            {
                reservation.Release();
                role.Release();
            }
        }
    }
}
