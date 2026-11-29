using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Inno.Core.Diagnostics.Tests;

[Collection("Diagnose")]
public sealed class DiagnosticHubTests : IDisposable
{
    private const string C_COMPILATION_DIAGNOSTICS = "Compilation";
    private const string C_IMPORT_DIAGNOSTICS = "Import";
    private const string C_RELOAD_DIAGNOSTICS = "Reload";

    private readonly Guid m_assetID = Guid.NewGuid();
    private readonly DiagnosticHub m_hub = new();
    private readonly IDisposable m_scope;

    public DiagnosticHubTests()
    {
        m_scope = m_hub.EnterScope();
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
        m_hub.Set(source, [Diagnostic.Error("FIRST", "Original")]);
        int publications = sink.replaceCount;
        IReadOnlyList<DiagnosticReport> snapshot = m_hub.Capture();
        Assert.Equal(publications, sink.replaceCount);
        m_hub.Set(source, [Diagnostic.Warning("SECOND", "Replacement")]);
        m_hub.Clear(source);
        Assert.Empty(m_hub.Capture());
        Assert.Equal("FIRST", Assert.Single(Assert.Single(snapshot).diagnostics).code);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void DiagnosticFactoriesCreateTheRequestedSeverityAndLocation()
    {
        var location = new DiagnosticLocation("Assets/Test.cs", 4, 2);

        Diagnostic info = Diagnostic.Info("I", "Info", location);
        Diagnostic warning = Diagnostic.Warning("W", "Warning");
        Diagnostic error = Diagnostic.Error("E", "Error");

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
            C_COMPILATION_DIAGNOSTICS,
            Diagnostic.Error("CS1001", "Expected identifier.", new DiagnosticLocation("Assets/Test.cs", 4, 2))
        );
        DiagnosticReport firstReport = Assert.Single(sink.reports);
        Diagnostic first = Assert.Single(firstReport.diagnostics);
        Assert.Equal("CS1001", first.code);
        Assert.Equal("Assets/Test.cs", first.location?.sourcePath);

        Diagnostics.Set(
            C_COMPILATION_DIAGNOSTICS,
            Diagnostic.Warning("CS0168", "Variable is declared but never used.")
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
        Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, Diagnostic.Error("A", "First"));
        Diagnostics.Set(C_RELOAD_DIAGNOSTICS, Diagnostic.Warning("B", "Second"));

        Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, []);

        DiagnosticReport remaining = Assert.Single(sink.reports);
        Assert.Equal(C_RELOAD_DIAGNOSTICS, remaining.source.displayName);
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
            C_IMPORT_DIAGNOSTICS,
            Diagnostic.Error("A", "First asset"),
            displayName: "Assets/First.asset"
        );
        Diagnostics.Set(
            otherAssetID,
            C_IMPORT_DIAGNOSTICS,
            Diagnostic.Warning("B", "Second asset"),
            displayName: "Assets/Second.asset"
        );

        Diagnostics.Clear(m_assetID, C_IMPORT_DIAGNOSTICS);

        DiagnosticReport remaining = Assert.Single(sink.reports);
        Assert.Equal("Assets/Second.asset", remaining.source.displayName);
        Diagnostics.Clear(otherAssetID, C_IMPORT_DIAGNOSTICS);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void SetSameGroupNameRemainsIndependentAcrossCallerTypes()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, Diagnostic.Error("A", "Primary caller"));
        OtherProducer.SetCompilation();

        Assert.Equal(2, sink.reports.Count);

        OtherProducer.ClearCompilation();
        Assert.Single(sink.reports);
        m_hub.UnregisterSink(sink);
    }

    [Fact]
    public void RegisterSinkReplaysEveryActiveReport()
    {
        Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, Diagnostic.Error("A", "First"));
        Diagnostics.Set(C_RELOAD_DIAGNOSTICS, Diagnostic.Warning("B", "Second"));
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

        Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, Diagnostic.Error("A", "Visible"));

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
        reporter.Publish(Diagnostic.Error("FRAME", "Same failure"));
        int published = sink.replaceCount;

        reporter.Publish(Diagnostic.Error("FRAME", "Same failure"));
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
        previous.Publish(Diagnostic.Error("OLD", "Old generation"));
        using DiagnosticReporter current = m_hub.CreateReporter(source);
        current.Publish(Diagnostic.Warning("NEW", "Current generation"));
        Assert.Throws<ObjectDisposedException>(() => previous.Publish(Diagnostic.Error("OLD", "Stale")));
        previous.Dispose();
        Assert.Equal("NEW", Assert.Single(Assert.Single(sink.reports).diagnostics).code);
    }

    [Fact]
    public void ReporterRejectsDuplicateReplacementWithoutChangingLastReport()
    {
        var sink = new ProbeSink();
        m_hub.RegisterSink(sink);
        using DiagnosticReporter reporter = m_hub.CreateReporter(new DiagnosticSource("tests.graph", "Graph"));
        reporter.Publish(Diagnostic.Info("GOOD", "Last good"));
        Diagnostic duplicate = Diagnostic.Error("BAD", "Duplicate");
        Assert.Throws<ArgumentException>(() => reporter.Replace([duplicate, duplicate]));
        Assert.Equal("GOOD", Assert.Single(Assert.Single(sink.reports).diagnostics).code);
    }

    public void Dispose()
    {
        Diagnostics.Clear(C_COMPILATION_DIAGNOSTICS);
        Diagnostics.Clear(C_RELOAD_DIAGNOSTICS);
        Diagnostics.Clear(m_assetID, C_IMPORT_DIAGNOSTICS);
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
            => Diagnostics.Set(C_COMPILATION_DIAGNOSTICS, Diagnostic.Error("B", "Other caller"));

        internal static void ClearCompilation() => Diagnostics.Clear(C_COMPILATION_DIAGNOSTICS);
    }
}
