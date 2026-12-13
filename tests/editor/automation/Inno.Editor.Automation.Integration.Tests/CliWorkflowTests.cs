using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Inno.Editor.Automation.Integration.Tests;

public sealed partial class CliWorkflowTests : IDisposable
{
    private const int MAX_DIAGNOSTIC_LENGTH = 8 * 1024;

    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoEditorCliIntegration", Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper m_output;

    public CliWorkflowTests(ITestOutputHelper output)
    {
        m_output = output;
    }

    [Fact]
    public async Task LockedProjectLaunchPreservesBothEditorsAndTheirIndependentCliRoutes()
    {
        string project = Path.Combine(m_root, "Original");
        string target = Path.Combine(m_root, "Target");
        await using EditorProcess original = await EditorProcess.OpenAsync(project);
        await using EditorProcess other = await EditorProcess.OpenAsync(target);
        Assert.NotEqual(original.sessionID, other.sessionID);
        await using CliProcess current = original.Attach("--stdio");
        await using CliProcess independent = other.Attach("--stdio");
        Succeeded(await current.SendAsync(new { operation = "queries" }));
        Succeeded(await independent.SendAsync(new { operation = "queries" }));

        await EditorProcess.AssertProjectLockedAsync(target);

        Succeeded(await current.SendAsync(new { operation = "execute", action = "scene/create-scene" }));
        JsonElement originalScenes = await current.SendAsync(new { operation = "query", query = "scene/scenes" });
        JsonElement otherScenes = await independent.SendAsync(new { operation = "query", query = "scene/scenes" });
        Succeeded(originalScenes);
        Succeeded(otherScenes);
        Assert.Equal(original.sessionID, originalScenes.GetProperty("sessionID").GetGuid());
        Assert.Equal(other.sessionID, otherScenes.GetProperty("sessionID").GetGuid());
        Assert.Single(originalScenes.GetProperty("data").EnumerateArray());
        Assert.Empty(otherScenes.GetProperty("data").EnumerateArray());
        await independent.FinishAsync();
        await current.FinishAsync();
    }

    [Fact]
    public async Task LateDiagnosticFaultIsObservedAfterBoundedWait()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<AggregateException?> observed = ObservePendingFault(pending.Task);

        await Assert.ThrowsAsync<TimeoutException>(() => pending.Task.WaitAsync(TimeSpan.FromMilliseconds(1)));
        pending.SetException(new IOException("late diagnostic failure"));
        AggregateException? failure = await observed;

        Assert.NotNull(failure);
        Assert.IsType<IOException>(Assert.Single(failure.InnerExceptions));
    }

    [Fact]
    public async Task DiagnosticCollectionAfterEditorExitIsBoundedAndPreservesOriginalFailure()
    {
        Directory.CreateDirectory(m_root);
        await using EditorProcess editor = await EditorProcess.OpenAsync(Path.Combine(m_root, "Project"));
        await editor.CloseAsync();

        var original = new InvalidOperationException("original test failure");
        Exception? observed = await Record.ExceptionAsync(async () =>
        {
            try
            {
                throw original;
            }
            finally
            {
                int? diagnosticsClient = await RetainScriptDiagnosticsAsync(editor).WaitAsync(TimeSpan.FromSeconds(35));
                int? logsClient = await RetainEditorLogsAsync(editor).WaitAsync(TimeSpan.FromSeconds(35));
                Assert.NotNull(diagnosticsClient);
                Assert.NotNull(logsClient);
                AssertProcessExited(diagnosticsClient.Value);
                AssertProcessExited(logsClient.Value);
            }
        });

        Assert.Same(original, observed);
    }

    [Fact]
    public async Task FileBatchBindsEarlierResultsWithoutImplicitlySaving()
    {
        Directory.CreateDirectory(m_root);
        string project = Path.Combine(m_root, "Project");
        string request = Path.Combine(m_root, "edit.json");
        File.WriteAllText(request, """
            {
              "operation": "batch",
              "name": "Create scene and object",
              "steps": [
                { "operation": "execute", "name": "scene", "action": "scene/create-scene" },
                {
                  "operation": "execute", "name": "object", "action": "scene/create-game-object",
                  "targets": [{ "result": "scene", "index": 0 }]
                }
              ]
            }
            """);
        Guid closedSessionID;
        await using (EditorProcess editor = await EditorProcess.OpenAsync(project))
        {
            closedSessionID = editor.sessionID;
            await using CliProcess process = editor.Attach("--file", request);
            JsonElement response = await process.ReadAsync();
            Succeeded(response);
            Assert.Single(response.GetProperty("data").GetProperty("scene").GetProperty("objects").EnumerateArray());
            Assert.Single(response.GetProperty("data").GetProperty("object").GetProperty("objects").EnumerateArray());
            await process.FinishAsync();
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(project, "Assets"), "*.iscene", SearchOption.AllDirectories));
        await using EditorProcess reopenedEditor = await EditorProcess.OpenAsync(project);
        Assert.NotEqual(closedSessionID, reopenedEditor.sessionID);
        await using CliProcess reopened = reopenedEditor.Attach("--stdio");
        JsonElement actions = await reopened.SendAsync(new { operation = "actions" });
        Succeeded(actions);
        Assert.NotEmpty(actions.GetProperty("data").EnumerateArray());
        JsonElement scenes = await reopened.SendAsync(new { operation = "query", query = "scene/scenes" });
        Succeeded(scenes);
        Assert.Empty(scenes.GetProperty("data").EnumerateArray());
        await reopened.FinishAsync();
    }

    [Fact]
    public async Task InvalidRequestFileIsRejectedBeforeSessionLookup()
    {
        Directory.CreateDirectory(m_root);
        string discovery = Path.Combine(m_root, "Sessions");
        string request = Path.Combine(m_root, "invalid.json");
        File.WriteAllText(request, "{\"operation\":\"execute\",\"arbitraryMethod\":\"DestroyAll\"}");
        await using var process = new CliProcess(
            "attach",
            "--session",
            Guid.NewGuid().ToString("D"),
            "--discovery",
            discovery,
            "--file",
            request
        );
        string error = await process.FinishAsync(expectedExit: 2);
        Assert.Contains("arbitraryMethod", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(discovery));
    }

    [Fact]
    public async Task ClientRoutingWorksWithoutAnEditor()
    {
        await using (var help = new CliProcess("--help"))
        {
            Assert.Equal("InnoEngine.Editor [project]", await help.ReadLineAsync());
            Assert.Equal("InnoEngine.Editor attach --session <id> (--stdio | --file <path> | --mcp)", await help.ReadLineAsync());
            Assert.Equal("InnoEngine.Editor sessions list", await help.ReadLineAsync());
            Assert.Null(await help.ReadLineAsync());
            Assert.Empty(await help.FinishAsync());
        }
        string discovery = Path.Combine(m_root, "EmptySessions");
        await using (var listing = new CliProcess("sessions", "list", "--discovery", discovery))
        {
            Assert.Empty(await listing.ReadRemainingAsync());
            Assert.Empty(await listing.FinishAsync());
        }
        await using var missing = new CliProcess(
            "attach",
            "--session",
            Guid.NewGuid().ToString("D"),
            "--discovery",
            discovery,
            "--stdio"
        );
        string error = await missing.FinishAsync(expectedExit: 1);
        Assert.Contains("selected Editor session has no discovery record", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(discovery));
    }

    [Fact]
    public async Task ActionsWithoutMenuPlacementExecuteThroughAttachedCli()
    {
        string project = Path.Combine(m_root, "Project");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess owner = editor.Attach("--stdio");
        JsonElement scene = await owner.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(scene);
        JsonElement created = await owner.SendAsync(new
        {
            operation = "execute",
            action = "scene/create-game-object",
            targets = new[] { Target(scene.GetProperty("data").GetProperty("objects")[0]) }
        });
        Succeeded(created);
        string contract = ArgumentContract(await owner.SendAsync(new { operation = "describe", action = "scene/set-object-active" }));
        JsonElement deactivated = await owner.SendAsync(new
        {
            operation = "execute",
            action = "scene/set-object-active",
            targets = new[] { Target(created.GetProperty("data").GetProperty("objects")[0]) },
            argumentContract = contract,
            arguments = false
        });
        Succeeded(deactivated);
        JsonElement inferred = await owner.SendAsync(new
        {
            operation = "execute",
            action = "scene/set-object-active",
            targets = new[] { Target(created.GetProperty("data").GetProperty("objects")[0]) },
            arguments = true
        });
        Succeeded(inferred);
        JsonElement unexpected = await owner.SendAsync(new
        {
            operation = "execute",
            action = "scene/create-scene",
            arguments = true
        });
        Assert.Equal("InvalidArguments", unexpected.GetProperty("status").GetString());
        Assert.Contains("takes no argument", unexpected.GetProperty("message").GetString());
        await owner.FinishAsync(expectedExit: 1);
    }

    [Fact]
    public async Task EditorLogsQueryReturnsRetainedEntriesAfterACursor()
    {
        string project = Path.Combine(m_root, "Project");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess owner = editor.Attach("--stdio");
        JsonElement queries = await owner.SendAsync(new { operation = "queries" });
        Succeeded(queries);
        JsonElement descriptor = System.Linq.Enumerable.Single(
            queries.GetProperty("data").EnumerateArray(),
            static value => value.GetProperty("query").GetString() == "editor/logs"
        );
        string contract = descriptor.GetProperty("argumentContract").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(descriptor.GetProperty("description").GetString()));
        JsonElement all = await owner.SendAsync(new
        {
            operation = "query",
            query = "editor/logs",
            argumentContract = contract,
            arguments = new { afterSequence = 0L }
        });
        Succeeded(all);
        JsonElement[] entries = [.. all.GetProperty("data").EnumerateArray()];
        long cursor = entries.Length == 0 ? 0 : entries[^1].GetProperty("sequence").GetInt64();
        JsonElement after = await owner.SendAsync(new
        {
            operation = "query",
            query = "editor/logs",
            argumentContract = contract,
            arguments = new { afterSequence = cursor }
        });
        Succeeded(after);
        Assert.All(
            after.GetProperty("data").EnumerateArray(),
            entry => Assert.True(entry.GetProperty("sequence").GetInt64() > cursor)
        );
        await owner.FinishAsync();
    }

    [Fact]
    public async Task AttachedClientsShareCompoundHistoryIdentityAndExplicitSave()
    {
        string project = Path.Combine(m_root, "Project");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        File.WriteAllText(Path.Combine(project, "Assets", "Note.txt"), "CLI note");
        File.WriteAllText(Path.Combine(project, "Assets", "Counter.cs"), """
            using InnoEngine.Assets;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            [StableTypeID("f5c983a8-84d5-4e56-b39d-9cefa9d2bce9")]
            public sealed class CliCounter : GameComponent
            {
                [SerializableProperty]
                public int value { get; set; }

                [SerializableProperty]
                public GameObject? linked { get; set; }

                [SerializableProperty]
                public TextAsset? note { get; set; }
            }
            """);
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess owner = editor.Attach("--stdio");
        JsonElement initial = await owner.SendAsync(new { operation = "query", query = "scene/scenes" });
        Succeeded(initial);
        Guid session = initial.GetProperty("sessionID").GetGuid();
        Assert.Equal(editor.sessionID, session);
        await EditorProcess.AssertProjectLockedAsync(project);
        Stopwatch listingElapsed = Stopwatch.StartNew();
        await using (var listing = new CliProcess("sessions", "list"))
        {
            try
            {
                JsonElement listed = Assert.Single(
                    await listing.ReadRemainingAsync(),
                    value => value.GetProperty("sessionID").GetGuid() == session
                );
                Succeeded(listed);
                await listing.FinishAsync();
            }
            catch
            {
                await RetainSessionListingFailureAsync(listing, session, listingElapsed.Elapsed);
                await RetainEditorLogsAsync(editor);
                RetainEditorFailure(editor);
                throw;
            }
        }
        JsonElement scene = await owner.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(scene);
        object sceneTarget = Target(scene.GetProperty("data").GetProperty("objects")[0]);
        Guid counter = await WaitForScriptTypeAsync(owner, editor, "Component", "CliCounter");
        JsonElement addDescription = await owner.SendAsync(new { operation = "describe", action = "inspector/add-component" });
        string addContract = ArgumentContract(addDescription);
        JsonElement propertyDescription = await owner.SendAsync(new { operation = "describe", action = "scene/set-property" });
        string propertyContract = ArgumentContract(propertyDescription);
        JsonElement begun = await owner.SendAsync(new { operation = "begin", name = "Create counter" });
        Succeeded(begun);
        Guid operation = begun.GetProperty("data").GetProperty("operationID").GetGuid();
        JsonElement created = await owner.SendAsync(new
        {
            operation = "execute",
            operationID = operation,
            action = "scene/create-game-object",
            targets = new[] { sceneTarget }
        });
        Succeeded(created);
        JsonElement objectReference = created.GetProperty("data").GetProperty("objects")[0];
        object objectTarget = Target(objectReference);
        JsonElement added = await owner.SendAsync(new
        {
            operation = "execute",
            operationID = operation,
            action = "inspector/add-component",
            targets = new[] { objectTarget },
            argumentContract = addContract,
            arguments = counter.ToString("D")
        });
        Succeeded(added);
        JsonElement componentReference = added.GetProperty("data").GetProperty("objects")[0];
        object componentTarget = Target(componentReference);
        JsonElement properties = await owner.SendAsync(
            new { operation = "query", query = "scene/properties", targets = new[] { componentTarget } }
        );
        Succeeded(properties);
        JsonElement value = properties.GetProperty("data").EnumerateArray().Single(property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == "value"
        ));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                operationID = operation,
                action = "scene/set-property",
                targets = new[] { componentTarget },
                argumentContract = propertyContract,
                arguments = new
                {
                    property = "value",
                    valueContract = value.GetProperty("contracts")[0].GetProperty("contract").GetString(),
                    json = "42"
                }
            })
        );
        JsonElement linked = properties.GetProperty("data").EnumerateArray().Single(property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == "linked"
        ));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                operationID = operation,
                action = "scene/set-property",
                targets = new[] { componentTarget },
                argumentContract = propertyContract,
                arguments = new
                {
                    property = "linked",
                    valueContract = linked.GetProperty("contracts")[0].GetProperty("contract").GetString(),
                    json = JsonSerializer.Serialize(SceneToken(objectReference))
                }
            })
        );
        string noteToken = await FindAssetAsync(owner, "Note.txt");
        JsonElement note = properties.GetProperty("data").EnumerateArray().Single(property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == "note"
        ));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                operationID = operation,
                action = "scene/set-property",
                targets = new[] { componentTarget },
                argumentContract = propertyContract,
                arguments = new
                {
                    property = "note",
                    valueContract = note.GetProperty("contracts")[0].GetProperty("contract").GetString(),
                    json = JsonSerializer.Serialize(noteToken)
                }
            })
        );
        Succeeded(await owner.SendAsync(new { operation = "commit", operationID = operation }));
        await using (CliProcess attached = editor.Attach("--stdio"))
        {
            JsonElement history = await attached.SendAsync(new { operation = "query", query = "editor/history" });
            Succeeded(history);
            Assert.Equal(2, history.GetProperty("data").GetProperty("undoCount").GetInt32());
            Succeeded(await attached.SendAsync(new { operation = "execute", action = "editor/undo" }));
            JsonElement undone = await owner.SendAsync(
                new { operation = "query", query = "scene/objects", targets = new[] { sceneTarget } }
            );
            Assert.Equal(0, undone.GetProperty("data").GetArrayLength());
            Succeeded(await attached.SendAsync(new { operation = "execute", action = "editor/redo" }));
            JsonElement stale = await attached.SendAsync(
                new { operation = "query", query = "scene/properties", targets = new[] { componentTarget } }
            );
            Assert.Equal("InvalidArguments", stale.GetProperty("status").GetString());
            JsonElement restoredObjects = await attached.SendAsync(
                new { operation = "query", query = "scene/objects", targets = new[] { sceneTarget } }
            );
            Succeeded(restoredObjects);
            JsonElement restoredObject = Assert.Single(restoredObjects.GetProperty("data").EnumerateArray()).GetProperty("reference");
            Assert.Equal(objectReference.GetProperty("persistentID").GetGuid(), restoredObject.GetProperty("persistentID").GetGuid());
            JsonElement restoredComponents = await attached.SendAsync(new
            {
                operation = "query",
                query = "scene/components",
                targets = new[] { Target(restoredObject) }
            });
            Succeeded(restoredComponents);
            JsonElement restoredComponent = restoredComponents.GetProperty("data").EnumerateArray().Single(component => (
                component.GetProperty("typeID").GetGuid() == counter
            )).GetProperty("reference");
            Assert.Equal(componentReference.GetProperty("persistentID").GetGuid(), restoredComponent.GetProperty("persistentID").GetGuid());
            JsonElement restored = await attached.SendAsync(new
            {
                operation = "query",
                query = "scene/properties",
                targets = new[] { Target(restoredComponent) }
            });
            Succeeded(restored);
            Assert.Contains(restored.GetProperty("data").EnumerateArray(), property => (
                property.GetProperty("inspection").GetProperty("name").GetString() == "value"
                && property.GetProperty("json").GetString() == "42"
            ));
            AssertLinked(restored, objectReference);
            AssertProperty(restored, "note", noteToken);
            Succeeded(await attached.SendAsync(new { operation = "execute", action = "editor/save" }));
            await attached.FinishAsync(expectedExit: 1);
        }
        await using (CliProcess interrupted = editor.Attach("--stdio"))
        {
            JsonElement pending = await interrupted.SendAsync(new { operation = "begin", name = "Disconnect" });
            Guid pendingID = pending.GetProperty("data").GetProperty("operationID").GetGuid();
            Succeeded(
                await interrupted.SendAsync(new
                {
                    operation = "execute",
                    operationID = pendingID,
                    action = "scene/create-game-object",
                    targets = new[] { sceneTarget }
                })
            );
            await interrupted.FinishAsync();
        }
        JsonElement afterDisconnect = default;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            afterDisconnect = await owner.SendAsync(new { operation = "query", query = "scene/objects", targets = new[] { sceneTarget } });
            Succeeded(afterDisconnect);
            if (afterDisconnect.GetProperty("data").GetArrayLength() == 1)
            {
                break;
            }
            await Task.Delay(10);
        }
        Assert.Equal(1, afterDisconnect.GetProperty("data").GetArrayLength());
        await owner.FinishAsync();
        await editor.CloseAsync();
        await using EditorProcess reopenedEditor = await EditorProcess.OpenAsync(project);
        Assert.NotEqual(session, reopenedEditor.sessionID);
        await using CliProcess reopened = reopenedEditor.Attach("--stdio");
        Assert.Equal(counter, await WaitForScriptTypeAsync(reopened, reopenedEditor, "Component", "CliCounter"));
        JsonElement reopenedScenes = await reopened.SendAsync(new { operation = "query", query = "scene/scenes" });
        Succeeded(reopenedScenes);
        JsonElement reloadedScene = Assert.Single(reopenedScenes.GetProperty("data").EnumerateArray());
        Assert.Equal(
            reopenedScenes.GetProperty("sessionID").GetGuid(),
            reloadedScene.GetProperty("reference").GetProperty("sessionID").GetGuid()
        );
        JsonElement reloadedObjects = await reopened.SendAsync(new
        {
            operation = "query",
            query = "scene/objects",
            targets = new[] { Target(reloadedScene.GetProperty("reference")) }
        });
        Succeeded(reloadedObjects);
        JsonElement reloadedObject = Assert.Single(reloadedObjects.GetProperty("data").EnumerateArray()).GetProperty("reference");
        Assert.Equal(objectReference.GetProperty("persistentID").GetGuid(), reloadedObject.GetProperty("persistentID").GetGuid());
        JsonElement reloadedComponents = await reopened.SendAsync(new
        {
            operation = "query",
            query = "scene/components",
            targets = new[] { Target(reloadedObject) }
        });
        Succeeded(reloadedComponents);
        JsonElement reloadedComponent = reloadedComponents.GetProperty("data").EnumerateArray().Single(component => (
            component.GetProperty("typeID").GetGuid() == counter
        )).GetProperty("reference");
        Assert.Equal(componentReference.GetProperty("persistentID").GetGuid(), reloadedComponent.GetProperty("persistentID").GetGuid());
        JsonElement reloadedValues = await reopened.SendAsync(new
        {
            operation = "query",
            query = "scene/properties",
            targets = new[] { Target(reloadedComponent) }
        });
        Succeeded(reloadedValues);
        Assert.Contains(reloadedValues.GetProperty("data").EnumerateArray(), property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == "value"
            && property.GetProperty("json").GetString() == "42"
        ));
        AssertLinked(reloadedValues, objectReference);
        AssertProperty(reloadedValues, "note", noteToken);
        await reopened.FinishAsync();
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public async Task SceneAssetOpenTargetReturnsAsAnUnchangedSessionBoundTarget()
    {
        Directory.CreateDirectory(m_root);
        string project = Path.Combine(m_root, "SceneOpenTargetProject");
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess client = editor.Attach("--stdio");

        JsonElement created = await client.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(created);
        JsonElement sceneTarget = created.GetProperty("data").GetProperty("objects")[0].Clone();
        JsonElement saved = await client.SendAsync(new { operation = "execute", action = "editor/save" });
        Succeeded(saved);
        JsonElement closed = await client.SendAsync(new
        {
            operation = "execute",
            action = "scene/unload-scene",
            targets = new[] { sceneTarget }
        });
        Succeeded(closed);

        JsonElement assets = await client.SendAsync(new { operation = "query", query = "scene/assets", count = 1000 });
        Succeeded(assets);
        JsonElement openTarget = assets.GetProperty("data")
            .EnumerateArray()
            .Single(asset => asset.GetProperty("openTarget").ValueKind == JsonValueKind.Object)
            .GetProperty("openTarget")
            .Clone();
        await using (EditorProcess foreign = await EditorProcess.OpenAsync(Path.Combine(m_root, "SceneOpenTargetForeignProject")))
        await using (CliProcess foreignClient = foreign.Attach("--stdio"))
        {
            JsonElement foreignOpen = await foreignClient.SendAsync(new
            {
                operation = "execute",
                action = "scene/load-scene-asset",
                targets = new[] { openTarget }
            });
            Assert.Equal("InvalidArguments", foreignOpen.GetProperty("status").GetString());
            JsonElement foreignScenes = await foreignClient.SendAsync(new { operation = "query", query = "scene/scenes" });
            Succeeded(foreignScenes);
            Assert.Empty(foreignScenes.GetProperty("data").EnumerateArray());
            await foreignClient.FinishAsync(expectedExit: 1);
        }
        JsonElement opened = await client.SendAsync(new
        {
            operation = "execute",
            action = "scene/load-scene-asset",
            targets = new[] { openTarget }
        });
        Succeeded(opened);
    }

    private async Task<Guid> WaitForScriptTypeAsync(
        CliProcess client,
        EditorProcess editor,
        string kind,
        string name
    ) {
        // Cold SDK resolution and script compilation can outlast an individual CLI request.
        // The test requires the published type, including after reopening the project.
        TimeSpan startupBudget = TimeSpan.FromMinutes(4);
        Stopwatch elapsed = Stopwatch.StartNew();
        do
        {
            JsonElement types = await client.SendAsync(
                new { operation = "query", query = "scene/types", arguments = kind, count = 1000 }
            );
            Succeeded(types);
            foreach (JsonElement type in types.GetProperty("data").EnumerateArray())
            {
                if (type.GetProperty("name").GetString() == name)
                {
                    return type.GetProperty("typeID").GetGuid();
                }
            }
            await Task.Delay(250);
        }
        while (elapsed.Elapsed < startupBudget);

        RetainEditorFailure(editor);
        await RetainScriptDiagnosticsAsync(editor);
        await RetainEditorLogsAsync(editor);
        throw new TimeoutException($"The Editor did not publish the project script type {name} within {startupBudget}.");
    }

    private async Task RetainSessionListingFailureAsync(
        CliProcess listing,
        Guid session,
        TimeSpan elapsed
    ) {
        string label = $"sessions list stderr (expected session {session:D})";
        WriteFailureDiagnostic("sessions list elapsed", elapsed.ToString("c", CultureInfo.InvariantCulture));
        try
        {
            WriteFailureDiagnostic(label, await listing.errorOutput.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic(label, $"(unavailable: {exception.Message})");
        }
    }

    private async Task<int?> RetainEditorLogsAsync(EditorProcess editor)
    {
        CliProcess client;
        try
        {
            client = editor.Attach("--stdio");
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/logs collection", $"unavailable: {exception.Message}");
            WriteFailureDiagnostic("editor/logs", $"(unavailable: {exception.Message})");
            return null;
        }

        int processID = client.processID;
        Task<JsonElement>? pending = null;
        try
        {
            pending = ReadEditorLogsAsync(client);
            JsonElement response = await pending.WaitAsync(TimeSpan.FromSeconds(1));
            WriteFailureDiagnostic("editor/logs collection", "completed");
            WriteFailureDiagnostic("editor/logs", response.GetRawText());
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/logs collection", $"unavailable: {exception.Message}");
            WriteFailureDiagnostic("editor/logs", $"(unavailable: {exception.Message})");
        }

        try
        {
            await client.DisposeAsync();
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/logs client disposal", $"(unavailable: {exception.Message})");
        }

        if (pending is not null)
        {
            try
            {
                _ = await pending.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception exception)
            {
                _ = ObservePendingFault(pending);
                WriteFailureDiagnostic("editor/logs response completion", $"(unavailable: {exception.Message})");
            }
        }

        return processID;
    }

    private async Task<int?> RetainScriptDiagnosticsAsync(EditorProcess editor)
    {
        CliProcess client;
        try
        {
            client = editor.Attach("--stdio");
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/diagnostics collection", $"unavailable: {exception.Message}");
            WriteFailureDiagnostic("editor/diagnostics", $"(unavailable: {exception.Message})");
            return null;
        }

        int processID = client.processID;
        Task<string?>? pending = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            pending = client.ReadEditorDiagnosticsAsync(timeout.Token);
            string? snapshot = await pending;
            WriteFailureDiagnostic(
                "editor/diagnostics collection",
                snapshot is null ? "unavailable: no response" : "completed"
            );
            WriteFailureDiagnostic("editor/diagnostics", snapshot ?? "(no response)");
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/diagnostics collection", $"unavailable: {exception.Message}");
            WriteFailureDiagnostic("editor/diagnostics", $"(unavailable: {exception.Message})");
        }

        try
        {
            await client.DisposeAsync();
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("editor/diagnostics client disposal", $"(unavailable: {exception.Message})");
        }

        if (pending is not null)
        {
            try
            {
                _ = await pending.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception exception)
            {
                _ = ObservePendingFault(pending);
                WriteFailureDiagnostic("editor/diagnostics response completion", $"(unavailable: {exception.Message})");
            }
        }

        return processID;
    }

    private void RetainEditorFailure(EditorProcess editor)
    {
        editor.RetainFailureOutput(WriteFailureDiagnostic);
        string project = editor.projectDirectory;
        WriteFailureDiagnostic("Failed temporary project", project);
        try
        {
            RetainLogTail(Path.Combine(project, "Logs", "EditorBoot.log"));
            RetainLogTail(Path.Combine(project, "Logs", "NativeRendering.log"));
            string root = Path.Combine(project, "Library", "PersistentData", "inno.editor", "Logs");
            if (!Directory.Exists(root)) return;

            foreach (string session in Directory.EnumerateDirectories(root).Take(2))
            {
                foreach (string path in Directory.EnumerateFiles(session)
                    .Take(16)
                    .Where(static path => (
                        Path.GetFileName(path).StartsWith("log_", StringComparison.Ordinal)
                        && Path.GetExtension(path) == ".log"
                    ))
                    .OrderByDescending(static path => Path.GetFileName(path), StringComparer.Ordinal)
                    .Take(2)
                ) {
                    RetainLogTail(path);
                }
            }
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic("Editor log discovery", $"(unavailable: {exception.Message})");
        }
    }

    private void RetainLogTail(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(0, stream.Length - MAX_DIAGNOSTIC_LENGTH);
            var tail = new byte[MAX_DIAGNOSTIC_LENGTH];
            int count = stream.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false);
            WriteFailureDiagnostic(path, Encoding.UTF8.GetString(tail, 0, count));
        }
        catch (Exception exception)
        {
            WriteFailureDiagnostic(path, $"(unavailable: {exception.Message})");
        }
    }

    private void WriteFailureDiagnostic(
        string label,
        string text
    ) {
        try
        {
            string tail = text.Length > MAX_DIAGNOSTIC_LENGTH ? text[^MAX_DIAGNOSTIC_LENGTH..] : text;
            m_output.WriteLine($"{label}:\n{(tail.Length == 0 ? "(empty)" : tail)}");
        }
        catch (Exception)
        {
            // Diagnostic output must not replace the original failure.
        }
    }

    private static void AssertProcessExited(int processID)
    {
        try
        {
            using Process process = Process.GetProcessById(processID);
            Assert.True(process.HasExited);
        }
        catch (ArgumentException)
        {
            // The process exited before it could be queried.
        }
    }

    private static async Task<JsonElement> ReadEditorLogsAsync(CliProcess client)
    {
        JsonElement queries = await client.SendAsync(new { operation = "queries" });
        Succeeded(queries);
        JsonElement descriptor = System.Linq.Enumerable.Single(
            queries.GetProperty("data").EnumerateArray(),
            static value => value.GetProperty("query").GetString() == "editor/logs"
        );
        string contract = descriptor.GetProperty("argumentContract").GetString()!;
        return await client.SendAsync(new
        {
            operation = "query",
            query = "editor/logs",
            argumentContract = contract,
            arguments = new { afterSequence = 0L }
        });
    }

    private static Task<AggregateException?> ObservePendingFault(Task pending)
        => pending.ContinueWith(
            static completed => completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

    private static object Target(JsonElement reference)
        => new
        {
            sessionID = reference.GetProperty("sessionID").GetGuid(),
            domain = reference.GetProperty("domain").GetInt32(),
            runtimeID = reference.GetProperty("runtimeID").GetInt32(),
            persistentID = reference.GetProperty("persistentID").GetGuid()
        };

    private static string SceneToken(JsonElement reference)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"scene/{reference.GetProperty("domain").GetInt32()}/{reference.GetProperty("runtimeID").GetInt32()}/{reference.GetProperty("persistentID").GetGuid():D}"
        );

    private static void AssertLinked(
        JsonElement properties,
        JsonElement target
    ) {
        string json = properties.GetProperty("data").EnumerateArray().Single(property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == "linked"
        )).GetProperty("json").GetString()!;
        string token = JsonSerializer.Deserialize<string>(json)!;
        Assert.EndsWith("/" + target.GetProperty("persistentID").GetGuid().ToString("D"), token, StringComparison.Ordinal);
    }

    private static async Task<string> FindAssetAsync(
        CliProcess client,
        string path
    ) {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            JsonElement assets = await client.SendAsync(new { operation = "query", query = "scene/assets", count = 1000 });
            Succeeded(assets);
            foreach (JsonElement asset in assets.GetProperty("data").EnumerateArray())
            {
                if (asset.GetProperty("path").GetString() == path)
                {
                    string token = asset.GetProperty("reference").GetString()!;
                    Assert.Equal(
                        "asset/"
                        + asset.GetProperty("persistentID").GetGuid().ToString("D")
                        + "/"
                        + asset.GetProperty("typeID").GetGuid().ToString("D"),
                        token
                    );
                    return token;
                }
            }
            await Task.Delay(50);
        }
        throw new InvalidOperationException("The asset query did not report " + path + ".");
    }

    private static void AssertProperty(
        JsonElement properties,
        string name,
        string token
    ) {
        string json = properties.GetProperty("data").EnumerateArray().Single(property => (
            property.GetProperty("inspection").GetProperty("name").GetString() == name
        )).GetProperty("json").GetString()!;
        Assert.Equal(token, JsonSerializer.Deserialize<string>(json));
    }

    private static string ArgumentContract(JsonElement description)
    {
        Succeeded(description);
        return Assert.Single(description.GetProperty("data").EnumerateArray()).GetProperty("argumentContract").GetString()!;
    }

    private static void Succeeded(JsonElement response)
        => Assert.True(response.GetProperty("status").GetString() == "Succeeded", response.GetRawText());
}
