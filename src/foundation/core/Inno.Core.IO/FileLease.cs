using System;
using System.IO;

namespace Inno.Core.IO;

/// <summary>
/// Owns shared reading or exclusive writing rights coordinated by independent processes.
/// </summary>
public sealed class FileLease : IDisposable
{
    private readonly FileStream m_stream;

    internal FileLease(FileStream stream)
    {
        m_stream = stream;
    }

    /// <summary>
    /// Releases ownership; repeated disposal has no effect and the lease file is retained.
    /// </summary>
    public void Dispose() => m_stream.Dispose();
}
