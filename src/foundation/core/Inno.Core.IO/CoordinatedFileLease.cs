using System;
using System.Threading;

namespace Inno.Core.IO;

/// <summary>
/// Holds a persistent owner gate throughout waiting for and using a retireable leaf lease.
/// </summary>
public sealed class CoordinatedFileLease : IDisposable
{
    private readonly FileLease m_owner;
    private FileLease? m_leaf;

    internal CoordinatedFileLease(
        FileLease owner,
        FileLease leaf
    ) {
        m_owner = owner;
        m_leaf = leaf;
    }

    /// <summary>
    /// Releases the leaf before its persistent owner gate; neither file is deleted.
    /// </summary>
    public void Dispose()
    {
        FileLease? leaf = Interlocked.Exchange(ref m_leaf, null);
        if (leaf is null)
        {
            return;
        }
        try
        {
            leaf.Dispose();
        }
        finally
        {
            m_owner.Dispose();
        }
    }
}
