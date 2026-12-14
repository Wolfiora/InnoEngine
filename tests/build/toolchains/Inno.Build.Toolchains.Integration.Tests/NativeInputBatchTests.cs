using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Toolchains.Integration.Tests;

public sealed class NativeInputBatchTests : IDisposable
{
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly string m_parent = Path.Combine(new PhysicalPathResolver().Resolve(Path.GetTempPath()), "InnoNativeInputBatch");
    private readonly string m_root;
    private readonly string m_source;

    public NativeInputBatchTests()
    {
        m_root = Path.Combine(m_parent, Guid.NewGuid().ToString("N"));
        m_source = Path.Combine(m_root, "Source");
        Directory.CreateDirectory(m_source);
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), string.Empty);
        for (int index = 0; index < 64; index++)
        {
            File.WriteAllText(Path.Combine(m_source, index.ToString("D2") + ".h"), new string((char)('A' + index % 26), 16 * 1024));
        }
    }

    [Fact]
    public async Task FailedBatchDrainsReadersAndDoesNotFreezePartialContent()
    {
        var context = new NativeBuildContext(m_root, "debug");
        NativeBuildInput[] inputs = [new NativeBuildInput("source", m_source)];
        using (var locked = new FileStream(Path.Combine(m_source, "63.h"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => Task.Run(() => m_nativeBuildFingerprint.Create(context, [], inputs)));
        }
        foreach (string path in Directory.EnumerateFiles(m_source))
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            exclusive.WriteByte((byte)'!');
        }
        Assert.Equal(m_nativeBuildFingerprint.Create([], inputs), m_nativeBuildFingerprint.Create(context, [], inputs));
    }

    [Fact]
    public void CancellationAfterInventoryCannotReturnSuccessfulPartialSnapshot()
    {
        var context = new NativeBuildContext(m_root, "debug");
        NativeBuildInput[] inputs = [new NativeBuildInput("source", m_source)];
        using var cancellation = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            m_nativeBuildFingerprint.Create(context, [], CancelAfterInventory(), cancellation.Token));
        foreach (string path in Directory.EnumerateFiles(m_source))
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            exclusive.WriteByte((byte)'!');
        }
        Assert.Equal(m_nativeBuildFingerprint.Create([], inputs), m_nativeBuildFingerprint.Create(context, [], inputs));

        IEnumerable<NativeBuildInput> CancelAfterInventory()
        {
            yield return inputs[0];
            cancellation.Cancel();
        }
    }

    public void Dispose()
    {
        if (!Path.GetFullPath(m_root).StartsWith(m_parent + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The native input fixture escaped its owner.");
        }
        Directory.Delete(m_root, recursive: true);
    }
}
