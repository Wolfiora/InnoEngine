using System;
using System.IO;
using System.Threading;
using Inno.Core.IO;

namespace Inno.Build.Bindings;

internal sealed class BindingGenerationPublication : IDisposable
{
    private readonly ProcessOwnedDirectory m_owner;

    private BindingGenerationPublication(
        string workingRoot,
        string destination,
        CancellationToken cancellationToken
    ) {
        this.managedDestination = destination;
        m_owner = ProcessOwnedDirectory.CreateAsync(workingRoot, cancellationToken).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Releases the owned candidate workspace after publication or cancellation.
    /// </summary>
    public void Dispose() => m_owner.Dispose();

    internal string managedDestination { get; }
    internal string bgcsCandidate => Path.Combine(m_owner.directory, "Bgcs");
    internal string targetCandidate => Path.Combine(m_owner.directory, "Managed");

    internal void Commit() => new AtomicDirectory().Install(targetCandidate, managedDestination);

    internal static BindingGenerationPublication CreateTarget(
        string workingRoot,
        string destination,
        CancellationToken cancellationToken
    ) => new(workingRoot, destination, cancellationToken);
}
