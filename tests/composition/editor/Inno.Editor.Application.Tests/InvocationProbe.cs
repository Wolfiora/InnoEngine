using System;
using System.Collections.Generic;
using System.Threading;

namespace Inno.Editor.Application.Tests;

// Reflection invokes these constructors and static methods without a test fixture argument.
internal sealed class InvocationProbe : IDisposable
{
    private static readonly AsyncLocal<InvocationProbe?> CURRENT = new();

    internal InvocationProbe()
    {
        if (CURRENT.Value is not null)
        {
            throw new InvalidOperationException("An invocation probe is already active.");
        }
        CURRENT.Value = this;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (ReferenceEquals(CURRENT.Value, this))
        {
            CURRENT.Value = null;
        }
    }

    internal List<string> invocations { get; } = [];

    internal static void Record(string name) => CURRENT.Value?.invocations.Add(name);
}
