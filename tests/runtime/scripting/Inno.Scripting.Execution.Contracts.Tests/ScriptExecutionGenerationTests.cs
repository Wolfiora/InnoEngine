using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionGenerationTests
{
    [Fact]
    public async Task PreparationPreservesModuleDependenciesAndAssetIdentity()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var fingerprint = new string('A', 64);
        var generation = new ScriptExecutionGeneration(
            fingerprint,
            Guid.NewGuid(),
            new Dictionary<string, string> { ["Plugin.dll"] = fingerprint },
            [
                new ScriptExecutionModule(
                    "Plugin",
                    "Plugin.dll",
                    true,
                    false,
                    ["Tools.dll", "Dependency.dll"],
                    ["Foundation"],
                    new Dictionary<string, bool> { ["Tools"] = true },
                    ["Dependency"]
                )
            ]
        );
        await ScriptExecutionGeneration.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        await generation.PrepareAsync(editor, CancellationToken.None);
        request.Position = 0;

        ScriptExecutionGeneration received = await ScriptExecutionGeneration.ReceiveAsync(worker, CancellationToken.None);

        Assert.Equal(generation.revision, received.revision);
        Assert.Equal(generation.directoryID, received.directoryID);
        Assert.Equal(generation.artifacts["Plugin.dll"], received.artifacts["Plugin.dll"]);
        ScriptExecutionModule module = Assert.Single(received.modules);
        Assert.Equal("Plugin", module.name);
        Assert.Equal("Plugin.dll", module.primary);
        Assert.True(module.plugin);
        Assert.False(module.editor);
        Assert.Equal(["Tools.dll", "Dependency.dll"], module.preload);
        Assert.Equal(["Foundation"], module.upstream);
        Assert.True(module.editorScopes["Tools"]);
        Assert.Equal(["Dependency"], module.managedDependencies);
    }

    [Fact]
    public async Task PreparationRejectsAnUnrelatedFrame()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        await channel.WriteAsync(new byte[] { 2 });
        request.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ScriptExecutionGeneration.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
    }
}
