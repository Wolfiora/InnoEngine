using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Extensibility.Modules;

namespace Inno.Core.Logging.Tests;

[Collection("Logging")]
public sealed class LoggingBehaviorTests : IDisposable
{
    private readonly LogSessionContext m_logContext = new();
    private readonly LogRouter m_router = new();
    private readonly IDisposable m_scope;

    public LoggingBehaviorTests()
    {
        m_scope = m_router.EnterScope();
        m_router.SetMinimumLevel(LogLevel.Debug);
    }

    [Fact]
    public void RetiredRouterRejectsNewObserversAndLogCalls()
    {
        using var router = new LogRouter();
        using IDisposable scope = router.EnterScope();
        router.Dispose();
        Assert.Throws<ObjectDisposedException>(() => router.sinkFailed += (
            _,
            _
        ) => {});
        Assert.Throws<ObjectDisposedException>(() => Log.Info("stale"));
    }

    [Fact]
    public void DuplicateRegistrationFailsWithoutChangingDelivery()
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);
        Assert.Throws<InvalidOperationException>(() => m_router.RegisterSink(sink));
        Log.Info("once");
        m_router.Flush();
        Assert.Equal("once", Assert.Single(sink.entries).message);
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void InlineDeliveryIsImmediateAndQuarantinesAFailingSink()
    {
        using var router = new LogRouter(deliveryMode: LogDeliveryMode.Inline);
        using IDisposable scope = router.EnterScope();
        using var healthy = new ProbeSink();
        var failing = new FailingSink();
        Exception? failure = null;
        router.sinkFailed += (
            _,
            exception
        ) => failure = exception;
        router.RegisterSink(failing);
        router.RegisterSink(healthy);
        Log.Warn("inline message");
        Assert.NotNull(failure);
        Assert.Single(healthy.entries);
        router.Flush();
        Assert.Single(healthy.entries);
        router.UnregisterSink(healthy);
    }

    [Fact]
    public void RouterLoggerRetainsExplicitAssemblyOwnership()
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);
        m_router.CreateLogger<LoggingBehaviorTests>().Write(LogLevel.Info, "Explicit source");
        m_router.Flush();
        LogEntry entry = Assert.Single(sink.entries);
        Assert.Equal(AssemblyDomain.InnoInternal, entry.domain);
        Assert.Equal("Explicit source", entry.message);
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void UnknownDeliveryPoliciesFailAtConstruction() => Assert.Throws<ArgumentOutOfRangeException>(
        () => new LogRouter(deliveryMode: (LogDeliveryMode)99)
    );

    [Theory]
    [InlineData("/build/Game/PlayerBehavior.cs")]
    [InlineData("C:/build/Game/PlayerBehavior.cs")]
    [InlineData("C:\\build\\Game\\PlayerBehavior.cs")]
    public void CompilerSourceCategoriesAreIndependentOfRuntimePathSeparators(string sourcePath)
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);
        Log.Info("Portable source", filePath: sourcePath, lineNumber: 42);
        m_router.Flush();

        LogEntry entry = Assert.Single(sink.entries);
        Assert.Equal("PlayerBehavior", entry.category);
        Assert.Equal(sourcePath, entry.file);
        Assert.Equal(42, entry.line);
        m_router.UnregisterSink(sink);
    }

    [Theory]
    [InlineData(LogDeliveryMode.Inline, false)]
    [InlineData(LogDeliveryMode.Inline, true)]
    [InlineData(LogDeliveryMode.Background, false)]
    [InlineData(LogDeliveryMode.Background, true)]
    public async Task BrokenFailureReportingCannotStopHealthySinkDelivery(
        LogDeliveryMode mode,
        bool failingObserver
    ) {
        using var router = new LogRouter(deliveryMode: mode);
        using IDisposable scope = router.EnterScope();
        using var healthy = new ProbeSink();
        var failing = new FailingSink();
        int reported = 0;
        if (failingObserver)
        {
            router.sinkFailed += (
                _,
                _
            ) => throw new InvalidOperationException("Expected observer failure.");
            router.sinkFailed += (
                _,
                _
            ) => reported++;
        }
        router.RegisterSink(failing);
        router.RegisterSink(healthy);
        TextWriter original = Console.Error;
        using var broken = new BrokenErrorWriter();
        try
        {
            Console.SetError(broken);
            Log.Info("first");
            Log.Info("second");
            await Task.Run(router.Flush).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, failing.receiveCount);
            Assert.Equal(failingObserver ? 1 : 0, reported);
            Assert.Equal(["first", "second"], healthy.entries.Select(static entry => entry.message));
        }
        finally
        {
            Console.SetError(original);
            router.UnregisterSink(healthy);
        }
    }

    [Fact]
    public void LogRouterDispatchesToRegisteredSink()
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);

        Log.Info("message-{0}", [42]);

        Assert.True(sink.WaitForCount(1, TimeSpan.FromSeconds(2)));
        Assert.Contains(sink.entries, e => e.message == "message-42" && e.level == LogLevel.Info);
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void CallSiteIsCapturedForPlainAndFormattedMessagesWithoutMethodReflection()
    {
        using var sink = new ProbeSink();
        LogSessionID session = LogSessionID.Create();
        using IDisposable scope = m_logContext.Enter(session);
        m_router.RegisterSink(sink);

        Log.Info("plain");
        Log.Warn("formatted-{0}", [73]);
        m_router.Flush();

        Assert.Equal(2, sink.entries.Length);
        Assert.All(sink.entries, entry =>
        {
            Assert.Equal(nameof(LoggingBehaviorTests), entry.category);
            Assert.Equal("LoggingBehaviorTests.cs", Path.GetFileName(entry.file));
            Assert.True(entry.line > 0);
            Assert.Null(entry.domain);
            Assert.Null(entry.scope);
            Assert.Equal("Unclassified", entry.origin);
            Assert.Equal(session, entry.sessionID);
        });
        Assert.Equal("plain", sink.entries[0].message);
        Assert.Equal("formatted-73", sink.entries[1].message);
        Assert.Equal(sink.entries[0].line + 1, sink.entries[1].line);
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void LogRouterRespectsMinimumLevel()
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);
        m_router.SetMinimumLevel(LogLevel.Warn);

        Log.Info("suppressed");
        Log.Warn("visible");

        Assert.True(sink.WaitForCount(1, TimeSpan.FromSeconds(2)));
        Assert.Single(sink.entries);
        Assert.Equal(LogLevel.Warn, sink.entries[0].level);
        Assert.Equal("visible", sink.entries[0].message);
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void LogRouterFlushDeliversEveryPreviouslyQueuedEntry()
    {
        using var sink = new ProbeSink();
        m_router.RegisterSink(sink);

        Log.Info("before-flush-1");
        Log.Info("before-flush-2");
        m_router.Flush();

        Assert.Contains(sink.entries, static entry => entry.message == "before-flush-1");
        Assert.Contains(sink.entries, static entry => entry.message == "before-flush-2");
        m_router.UnregisterSink(sink);
    }

    [Fact]
    public void LogRouterFlushCompletesWithoutRegisteredSinks()
    {
        Log.Info("discarded-before-flush");

        m_router.Flush();
    }

    [Fact]
    public void ConsoleLogSinkDeliversMessagesWithoutQuarantiningTheSink()
    {
        TextWriter originalOutput = Console.Out;
        using var output = new StringWriter();
        var sink = new ConsoleLogSink();
        Exception? failure = null;
        m_router.sinkFailed += (
            _,
            exception
        ) => failure = exception;
        m_router.RegisterSink(sink);
        try
        {
            Console.SetOut(output);
            Log.Warn("console-warning");
            Log.Error("console-error");
            m_router.Flush();

            Assert.Null(failure);
            Assert.Contains("console-warning", output.ToString());
            Assert.Contains("console-error", output.ToString());
        }
        finally
        {
            m_router.UnregisterSink(sink);
            Console.SetOut(originalOutput);
        }
    }

    [Fact]
    public void FailingSinkIsReportedQuarantinedAndDoesNotBlockHealthySinks()
    {
        var failing = new FailingSink();
        using var healthy = new ProbeSink();
        ILogSink? reportedSink = null;
        Exception? reportedFailure = null;
        m_router.sinkFailed += (
            sink,
            failure
        ) =>
        {
            reportedSink = sink;
            reportedFailure = failure;
        };
        m_router.RegisterSink(failing);
        m_router.RegisterSink(healthy);

        Log.Info("first");
        Log.Info("second");
        m_router.Flush();

        Assert.Same(failing, reportedSink);
        Assert.IsType<InvalidOperationException>(reportedFailure);
        Assert.Equal(1, failing.receiveCount);
        Assert.Equal(["first", "second"], healthy.entries.Select(static entry => entry.message));
        m_router.UnregisterSink(healthy);
    }

    [Fact]
    public void FileLogSinkWritesEntriesAndRotates()
    {
        string dir = Path.Combine(Path.GetTempPath(), "InnoLoggingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        using var sink = new FileLogSink(dir, maxFileSizeBytes: 256, maxFiles: 3);
        m_router.RegisterSink(sink);

        for (int i = 0; i < 80; i++)
        {
            Log.Warn("line-{0}", [i]);
        }

        m_router.Flush();
        m_router.UnregisterSink(sink);
        sink.Dispose();

        string[] files = Directory.GetFiles(dir, FileLogSink.LOG_FILE_PREFIX + "*.log");
        string combined = string.Join(Environment.NewLine, files.Select(File.ReadAllText));
        Assert.Contains("line-79", combined);
        Assert.True(files.Length <= 3);
        Assert.All(files, static file => Assert.Equal(".log", Path.GetExtension(file)));
    }

    public void Dispose()
    {
        m_scope.Dispose();
        m_router.Dispose();
    }

    private sealed class ProbeSink : ILogSink, IDisposable
    {
        private readonly ConcurrentQueue<LogEntry> m_entries = new();
        private readonly ManualResetEventSlim m_signal = new(initialState: false);

        public LogEntry[] entries => m_entries.ToArray();

        public void Receive(LogEntry entry)
        {
            m_entries.Enqueue(entry);
            m_signal.Set();
        }

        public bool WaitForCount(
            int count,
            TimeSpan timeout
        ) {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (m_entries.Count >= count)
                {
                    return true;
                }

                m_signal.Wait(TimeSpan.FromMilliseconds(20));
                m_signal.Reset();
            }

            return m_entries.Count >= count;
        }

        public void Dispose() => m_signal.Dispose();
    }

    private sealed class BrokenErrorWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value) => throw new IOException("The error channel is closed.");
    }

    private sealed class FailingSink : ILogSink
    {
        public void Receive(LogEntry entry)
        {
            _ = entry;
            receiveCount++;
            throw new InvalidOperationException("Expected sink failure.");
        }

        internal int receiveCount { get; private set; }
    }
}
