using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Inno.Core.Diagnostics.Tests;

[Collection("Diagnose")]
public sealed class DiagnosticHubTests : IDisposable
{
    private const string COMPILATION_DIAGNOSTICS = "Compilation";
    private const string IMPORT_DIAGNOSTICS = "Import";
    private const string RELOAD_DIAGNOSTICS = "Reload";

    private readonly Guid m_assetID = Guid.NewGuid();
    private readonly DiagnosticHub m_hub = new();
    private readonly IDisposable m_scope;

    public DiagnosticHubTests()
    {
        m_scope = m_hub.EnterScope();
    }

    [Fact]
    public void RetiredHubRejectsNewObservers()
    {
        using var hub = new DiagnosticHub();
        hub.Dispose();
        Assert.Throws<ObjectDisposedException>(() => hub.sinkFailed += _ => {});
    }

    [Fact]
    public void RetiredHubRejectsStaleCallsAndReopeningDoesNotReplaySubscriptions()
    {
        using var previous = new DiagnosticHub();
        var sink = new CountingSink();
        previous.RegisterSink(sink);
        Assert.Throws<InvalidOperationException>(() => previous.RegisterSink(sink));
        using DiagnosticReporter reporter = previous.CreateReporter(new DiagnosticSource("project", "Project"));
        using IDisposable scope = previous.EnterScope();
        var failure = new Diagnostic(DiagnosticSeverity.Error, "BUILD", "Build failed.");
        Diagnostics.Set(COMPILATION_DIAGNOSTICS, failure);

        previous.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reporter.Publish(failure));
        Assert.Throws<ObjectDisposedException>(static () => Diagnostics.Clear(COMPILATION_DIAGNOSTICS));
        Assert.Throws<ObjectDisposedException>(() => previous.RegisterSink(sink));

        using var reopened = new DiagnosticHub();
        using IDisposable reopenedScope = reopened.EnterScope();
        Assert.Empty(reopened.Capture());
        Diagnostics.Set(COMPILATION_DIAGNOSTICS, failure);
        Assert.Single(reopened.Capture());
        Assert.Equal(1, sink.replaceCount);
    }

    [Fact]
    public void CandidateOriginIsCopiedAndReplacesOnlyItsOwnPublication()
    {
        Guid contribution = Guid.NewGuid();
        Guid related = Guid.NewGuid();
        Guid[] types = [related, contribution, related];
        using DiagnosticReporter reporter = m_hub.CreateReporter(new DiagnosticSource("tests.activation", "Activation"));
        var origin = new DiagnosticOrigin("Plugin.one", 2, contribution, types, "one", "candidate-a");
        types[0] = Guid.NewGuid();
        Assert.Equal(2, origin.relatedTypeIDs.Count);
        Assert.Contains(related, origin.relatedTypeIDs);
        var first = new Diagnostic("ACTIVATE", "Constructor failed.", DiagnosticSeverity.Error, "Plugin.one") { origin = origin };
        reporter.Publish(first);
        reporter.Publish(new Diagnostic("ACTIVATE", "Other plugin failed.", DiagnosticSeverity.Error, "Plugin.two"));
        reporter.Publish(new Diagnostic("ACTIVATE", "Constructor failed.", DiagnosticSeverity.Error, "Plugin.one")
        {
            origin = new DiagnosticOrigin("Plugin.one", 2, contribution, [contribution, related], "one", "candidate-a")
        });
        Assert.Same(first, Assert.Single(m_hub.Capture()).diagnostics.Single(value => value.semanticID == "Plugin.one"));
        reporter.Publish(new Diagnostic("ACTIVATE", "Constructor failed.", DiagnosticSeverity.Error, "Plugin.one")
        {
            origin = new DiagnosticOrigin("Plugin.one", 3, contribution, [contribution, related], "one", "candidate-b")
        });
        Diagnostic replacement = Assert.Single(m_hub.Capture()).diagnostics.Single(value => value.semanticID == "Plugin.one");
        Assert.NotEqual(first.id, replacement.id);
        Assert.Equal(3, replacement.origin!.generation);
        Assert.Equal("candidate-a", first.origin!.inputID);
        reporter.Resolve("ACTIVATE", "Plugin.one");
        Assert.Equal("Plugin.two", Assert.Single(Assert.Single(m_hub.Capture()).diagnostics).semanticID);
    }

    [Fact]
    public void CaptureRetainsPublishedValuesWithoutObservingLaterReplacements()
    {
        var sink = new CountingSink();
        m_hub.RegisterSink(sink);
        var source = new DiagnosticSource("tests.snapshot", "Snapshot");
        m_hub.Set(source, [new Diagnostic(DiagnosticSeverity.Error, "FIRST", "Original")]);
        int publications = sink.replaceCount;
        IReadOnlyList<DiagnosticReport> snapshot = m_hub.Capture();
        Assert.Equal(publications, sink.replaceCount);
        m_hub.Set(source, [new Diagnostic(DiagnosticSeverity.Warning, "SECOND", "Replacement")]);
        m_hub.Clear(source);
        Assert.Empty(m_hub.Capture());
        Assert.Equal("FIRST", Assert.Single(Assert.Single(snapshot).diagnostics).code);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void DiagnosticConstructorPreservesTheRequestedSeverityAndLocation()
    {
        var location = new DiagnosticLocation("Assets/Test.cs", 4, 2);

        var info = new Diagnostic(DiagnosticSeverity.Info, "I", "Info", location);
        var warning = new Diagnostic(DiagnosticSeverity.Warning, "W", "Warning");
        var error = new Diagnostic(DiagnosticSeverity.Error, "E", "Error");

        Assert.Equal(DiagnosticSeverity.Info, info.severity);
        Assert.Equal(location, info.location);
        Assert.Equal(DiagnosticSeverity.Warning, warning.severity);
        Assert.Equal(DiagnosticSeverity.Error, error.severity);
    }

    [Fact]
    public void SetReplacesTheCompleteReportOwnedByOneCallerGroup()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);

        Diagnostics.Set(
            COMPILATION_DIAGNOSTICS,
            new Diagnostic(DiagnosticSeverity.Error, "CS1001", "Expected identifier.", new DiagnosticLocation("Assets/Test.cs", 4, 2))
        );
        DiagnosticReport firstReport = Assert.Single(sink.reports);
        Diagnostic first = Assert.Single(firstReport.diagnostics);
        Assert.Equal("CS1001", first.code);
        Assert.Equal("Assets/Test.cs", first.location?.sourcePath);

        Diagnostics.Set(
            COMPILATION_DIAGNOSTICS,
            new Diagnostic(DiagnosticSeverity.Warning, "CS0168", "Variable is declared but never used.")
        );

        DiagnosticReport replacementReport = Assert.Single(sink.reports);
        Diagnostic replacement = Assert.Single(replacementReport.diagnostics);
        Assert.Equal("CS0168", replacement.code);
        Assert.Equal(DiagnosticSeverity.Warning, replacement.severity);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void SetEmptyCollectionClearsOnlyItsCallerGroup()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        Diagnostics.Set(COMPILATION_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Error, "A", "First"));
        Diagnostics.Set(RELOAD_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Warning, "B", "Second"));

        Diagnostics.Set(COMPILATION_DIAGNOSTICS, []);

        DiagnosticReport remaining = Assert.Single(sink.reports);
        Assert.Equal(RELOAD_DIAGNOSTICS, remaining.source.displayName);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void SetTargetedReportsRemainIndependent()
    {
        var sink = new ProbeSink();
        Guid otherAssetID = Guid.NewGuid();
        m_hub.RegisterSink(sink);
        Diagnostics.Set(
            m_assetID,
            IMPORT_DIAGNOSTICS,
            new Diagnostic(DiagnosticSeverity.Error, "A", "First asset"),
            displayName: "Assets/First.asset"
        );
        Diagnostics.Set(
            otherAssetID,
            IMPORT_DIAGNOSTICS,
            new Diagnostic(DiagnosticSeverity.Warning, "B", "Second asset"),
            displayName: "Assets/Second.asset"
        );

        Diagnostics.Clear(m_assetID, IMPORT_DIAGNOSTICS);

        DiagnosticReport remaining = Assert.Single(sink.reports);
        Assert.Equal("Assets/Second.asset", remaining.source.displayName);
        Diagnostics.Clear(otherAssetID, IMPORT_DIAGNOSTICS);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void SetSameGroupNameRemainsIndependentAcrossCallerTypes()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        Diagnostics.Set(COMPILATION_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Error, "A", "Primary caller"));
        OtherProducer.SetCompilation();

        Assert.Equal(2, sink.reports.Count);

        OtherProducer.ClearCompilation();
        Assert.Single(sink.reports);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void RegisterSinkReplaysEveryActiveReport()
    {
        Diagnostics.Set(COMPILATION_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Error, "A", "First"));
        Diagnostics.Set(RELOAD_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Warning, "B", "Second"));
        var sink = new ProbeSink();

        m_hub.RegisterSink(sink);

        Assert.Equal(2, sink.reports.Count);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void SinkFailureDoesNotPreventOtherSinksFromReceivingState()
    {
        var failingSink = new FailingSink();
        var sink = new ProbeSink();
        m_hub.RegisterSink(failingSink);
        m_hub.RegisterSink(sink);

        Diagnostics.Set(COMPILATION_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Error, "A", "Visible"));

        Assert.Single(sink.reports);
        m_hub.UnregisterSink(failingSink);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void ReporterReplacesIssueByIdentityAndResolvesOnlyItsOwnIssue()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        using DiagnosticReporter reporter = m_hub.CreateReporter(new DiagnosticSource("tests.audio", "Audio"));
        reporter.Publish(new Diagnostic("LOAD", "First", DiagnosticSeverity.Warning, objectID: m_assetID));
        reporter.Publish(new Diagnostic("LOAD", "Updated", DiagnosticSeverity.Error, objectID: m_assetID));
        Assert.Equal("Updated", Assert.Single(Assert.Single(sink.reports).diagnostics).message);
        reporter.Publish(new Diagnostic("DEVICE", "Muted", DiagnosticSeverity.Warning));
        reporter.Resolve("LOAD", objectID: m_assetID);
        Assert.Equal("DEVICE", Assert.Single(Assert.Single(sink.reports).diagnostics).code);
        reporter.Dispose();
        Assert.Empty(sink.reports);
    }

    [Fact]
    public void ReporterDoesNotRepublishUnchangedIssueOrAlreadyResolvedIdentity()
    {
        var sink = new CountingSink();
        m_hub.RegisterSink(sink);
        using DiagnosticReporter reporter = m_hub.CreateReporter(new DiagnosticSource("tests.frame", "Frame"));
        reporter.Publish(new Diagnostic(DiagnosticSeverity.Error, "FRAME", "Same failure"));
        int published = sink.replaceCount;

        reporter.Publish(new Diagnostic(DiagnosticSeverity.Error, "FRAME", "Same failure"));
        Assert.Equal(published, sink.replaceCount);

        reporter.Resolve("FRAME");
        int resolved = sink.replaceCount;
        reporter.Resolve("FRAME");
        Assert.Equal(resolved, sink.replaceCount);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void OldReporterCannotPublishOrClearReplacementGeneration()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        var source = new DiagnosticSource("tests.renderer", "Renderer");
        using DiagnosticReporter previous = m_hub.CreateReporter(source);
        previous.Publish(new Diagnostic(DiagnosticSeverity.Error, "OLD", "Old generation"));
        using DiagnosticReporter current = m_hub.CreateReporter(source);
        current.Publish(new Diagnostic(DiagnosticSeverity.Warning, "NEW", "Current generation"));
        Assert.Throws<ObjectDisposedException>(() => previous.Publish(new Diagnostic(DiagnosticSeverity.Error, "OLD", "Stale")));
        previous.Dispose();
        Assert.Equal("NEW", Assert.Single(Assert.Single(sink.reports).diagnostics).code);
    }

    [Fact]
    public void ReporterRejectsDuplicateReplacementWithoutChangingLastReport()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        using DiagnosticReporter reporter = m_hub.CreateReporter(new DiagnosticSource("tests.graph", "Graph"));
        reporter.Publish(new Diagnostic(DiagnosticSeverity.Info, "GOOD", "Last good"));
        var duplicate = new Diagnostic(DiagnosticSeverity.Error, "BAD", "Duplicate");
        Assert.Throws<ArgumentException>(() => reporter.Replace([duplicate, duplicate]));
        Assert.Equal("GOOD", Assert.Single(Assert.Single(sink.reports).diagnostics).code);
    }

    public void Dispose()
    {
        Diagnostics.Clear(COMPILATION_DIAGNOSTICS);
        Diagnostics.Clear(RELOAD_DIAGNOSTICS);
        Diagnostics.Clear(m_assetID, IMPORT_DIAGNOSTICS);
        m_scope.Dispose();
    }

    private sealed class ProbeSink : IDiagnosticSink
    {
        private readonly Dictionary<string, DiagnosticReport> m_reports = new(StringComparer.Ordinal);

        public void Replace(DiagnosticReport report) => m_reports[report.source.id] = report;

        public void Clear(DiagnosticSource source) => m_reports.Remove(source.id);

        internal IReadOnlyList<DiagnosticReport> reports => m_reports.Values.ToArray();
    }

    private sealed class FailingSink : IDiagnosticSink
    {
        public void Replace(DiagnosticReport report) => throw new InvalidOperationException("Expected test failure.");

        public void Clear(DiagnosticSource source) => throw new InvalidOperationException("Expected test failure.");
    }

    private sealed class CountingSink : IDiagnosticSink
    {
        public void Replace(DiagnosticReport report) => replaceCount++;

        public void Clear(DiagnosticSource source) {}

        internal int replaceCount { get; private set; }
    }

    private static class OtherProducer
    {
        internal static void SetCompilation()
            => Diagnostics.Set(COMPILATION_DIAGNOSTICS, new Diagnostic(DiagnosticSeverity.Error, "B", "Other caller"));

        internal static void ClearCompilation() => Diagnostics.Clear(COMPILATION_DIAGNOSTICS);
    }
}
