using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;
using Xunit;
using Inno.Build.TaskHosting;
using Inno.Build.Toolchains;

namespace Inno.Build.Integration.Tests;

public sealed class BindingToolchainTaskTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoBindingTask", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrCanceledDefinitionCannotCreateGenerationCandidates(bool canceled)
    {
        Directory.CreateDirectory(m_root);
        var engine = new RecordingBuildEngine();
        var task = new MaterializeBindingsTask
        {
            EngineRoot = m_root,
            ComponentID = "fixture",
            ComponentProject = Path.Combine(m_root, "Fixture.csproj"),
            Source = Path.Combine(m_root, "Generated", "unregistered-fixture", "Managed", "Bindings.cs"),
            TargetID = "unregistered-fixture",
            BuildEngine = engine,
            IntermediateDirectory = Path.Combine(m_root, "obj")
        };
        if (canceled)
        {
            task.Cancel();
        }

        Assert.False(task.Execute());
        Assert.NotEmpty(engine.errors);
        Assert.False(Directory.Exists(task.IntermediateDirectory));
        Assert.False(Directory.Exists(Path.Combine(m_root, "artifacts", "bindings")));
        Assert.Empty(task.MaterializedSource);
    }

    public void Dispose() => Directory.Delete(m_root, recursive: true);

    private sealed class RecordingBuildEngine : IBuildEngine
    {
        public List<string> errors { get; } = [];
        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => "fixture.proj";

        public void LogErrorEvent(BuildErrorEventArgs e) => errors.Add(e.Message ?? string.Empty);

        public void LogWarningEvent(BuildWarningEventArgs e) {}

        public void LogMessageEvent(BuildMessageEventArgs e) {}

        public void LogCustomEvent(CustomBuildEventArgs e) {}

        public bool BuildProjectFile(
            string projectFileName,
            string[] targetNames,
            IDictionary globalProperties,
            IDictionary targetOutputs
        ) => throw new NotSupportedException();
    }
}
