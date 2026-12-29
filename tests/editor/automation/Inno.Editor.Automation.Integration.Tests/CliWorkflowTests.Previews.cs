using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Editor.Automation.Integration.Tests;

public sealed partial class CliWorkflowTests
{
    [Fact]
    public async Task AttachedPreviewSupportsScopedPlayTestsAndVirtualTextEntry()
    {
        string project = Path.Combine(m_root, "TextProject");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Editor"));
        File.WriteAllText(Path.Combine(project, "Assets", "Editor", "PlayTestViewportContributor.editor.cs"), """
            using System;
            using InnoEngine.Rendering;
            using InnoEditor.Rendering;

            [EditorViewportContributorExtension("tests.cli.playtest-game-output", "inno.editor.viewport.game")]
            public sealed class PlayTestViewportContributor : EditorViewportContributor
            {
                private const string PIPELINE_ID = "tests.cli.playtest-game-output";

                public override bool CanContribute(EditorViewportContext context)
                    => context.kind.value == "inno.editor.viewport.game"
                       && (context.viewportID.StartsWith("inno.editor.preview.", StringComparison.Ordinal)
                           || context.viewportID == "game-view");

                public override EditorViewportContribution Build(EditorViewportContext context)
                {
                    _ = context;
                    return new EditorViewportContribution(
                        new RenderFrameData(),
                        new RenderPipelineAsset { pipelineTypeId = PIPELINE_ID }
                    );
                }
            }
            """);
        File.WriteAllText(Path.Combine(project, "Assets", "Editor", "PlayTestViewportPipeline.editor.cs"), """
            using InnoEngine.Rendering;

            [RenderPipelineExtension("tests.cli.playtest-game-output")]
            public sealed class PlayTestViewportPipeline : RenderPipeline
            {
                public override void Build(RenderPipelineContext context)
                {
                    RasterPassBuilder pass = context.graph.AddRasterPass(
                        "PlayTest viewport output",
                        new RenderPhaseID("tests.cli.playtest-game-output"),
                        0,
                        static (_, _) => {}
                    );
                    if (context.outputTexture.isValid)
                    {
                        pass.UseColorAttachment(
                            context.outputTexture,
                            0,
                            RenderLoadAction.Clear,
                            RenderStoreAction.Store,
                            new RenderClearColor(0f, 0f, 0f, 1f)
                        );
                    }
                    else
                    {
                        pass.ClearPresentationTarget(default).HasSideEffect();
                    }
                }
            }
            """);
        File.WriteAllText(Path.Combine(project, "Assets", "PreviewAudio.test.cs"), """
            using System;
            using InnoEditor.PlayMode;
            using InnoEngine.Audio;
            using InnoEngine.Input;
            using InnoEngine.Scene;
            using InnoEngine.UI;

            public sealed class PreviewAudio
            {
                private readonly TestAssert m_assert = new();
                private readonly GameScene? m_constructedScene = World.activeScene;
                private readonly UIContextHandle m_ui = UI.CreateContext(new UIContextOptions("Play test", 64, 64));

                public PreviewAudio()
                {
                    m_assert.True(Audio.SetBusVolume(AudioBusID.master, 0.25f), "Preview audio is unavailable during construction.");
                }

                [PlayTest]
                public void UsesPreviewAudio(PlayTestContext context)
                {
                    m_assert.Equal(context.scene, m_constructedScene);
                    m_assert.Equal(context.scene, World.activeScene);
                    UI.SetViewport(m_ui, 96, 64);
                    ulong generation = context.outputGeneration;
                    m_assert.True(generation != 0, "The preview output generation is unavailable.");
                    var zeroGenerationInput = new EditorRuntimeInput
                    {
                        kind = EditorRuntimeInputKind.FocusAcquire,
                        outputGeneration = 0
                    };
                    bool zeroGenerationRejected = false;
                    try
                    {
                        context.Input(zeroGenerationInput);
                    }
                    catch (InvalidOperationException exception) when (
                        exception.Message.Contains("stale", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        zeroGenerationRejected = true;
                    }
                    m_assert.True(
                        zeroGenerationRejected && zeroGenerationInput.outputGeneration == 0,
                        "The explicit zero generation was not rejected unchanged."
                    );
                    ulong staleGeneration = generation > 1 ? generation - 1 : generation + 1;
                    var staleGenerationInput = new EditorRuntimeInput
                    {
                        kind = EditorRuntimeInputKind.FocusAcquire,
                        outputGeneration = staleGeneration
                    };
                    bool staleGenerationRejected = false;
                    try
                    {
                        context.Input(staleGenerationInput);
                    }
                    catch (InvalidOperationException exception) when (
                        exception.Message.Contains("stale", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        staleGenerationRejected = true;
                    }
                    m_assert.True(
                        staleGenerationRejected && staleGenerationInput.outputGeneration == staleGeneration,
                        "The explicit stale generation was not rejected unchanged."
                    );
                    var unfocusedKeyDown = new EditorRuntimeInput
                    {
                        kind = EditorRuntimeInputKind.KeyDown,
                        key = KeyCode.A,
                        outputGeneration = generation
                    };
                    bool unfocusedKeyDownRejected = false;
                    try
                    {
                        context.Input(unfocusedKeyDown);
                    }
                    catch (InvalidOperationException exception) when (
                        exception.Message.Contains("focus", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        unfocusedKeyDownRejected = true;
                    }
                    m_assert.True(
                        unfocusedKeyDownRejected && unfocusedKeyDown.outputGeneration == generation,
                        "Current-generation key input was accepted before focus acquisition."
                    );
                    context.Input(new EditorRuntimeInput
                    {
                        kind = EditorRuntimeInputKind.FocusAcquire,
                        outputGeneration = generation
                    });
                    context.scene.name = "PlayTest input awaiting press";
                    context.KeyDown(KeyCode.A);
                    context.Step();
                    m_assert.True(context.scene.name == "PlayTest key down", "The preview did not read the injected key.");
                    context.KeyUp(KeyCode.A);
                    context.Step();
                    m_assert.True(context.scene.name == "PlayTest key up", "The preview did not read the released key.");
                    m_assert.True(Audio.SetBusVolume(AudioBusID.master, 0.5f), "Preview audio scope was lost after stepping.");
                    m_assert.Equal(context.scene, World.activeScene);
                    UI.DestroyContext(m_ui);
                }
            }
            """);
        File.WriteAllText(Path.Combine(project, "Assets", "TextEntry.cs"), """
            using InnoEngine.Input;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;

            [StableTypeID("dcb99335-666a-45a4-9642-7818bd49decc")]
            public sealed class TextEntry : GameSystem
            {
                private TextInputSession? m_request;

                protected override void Start()
                {
                    m_request = Input.BeginTextInput(new TextInputArea(1, 2, 3, 4));
                    scene.name = "Text request opened";
                }

                protected override void OnUpdate()
                {
                    if (m_request is null || Input.snapshot.textInput.Count == 0)
                    {
                        return;
                    }

                    m_request.Update(new TextInputArea(5, 6, 7, 8));
                    m_request.Dispose();
                    m_request = null;
                    using TextInputSession reopened = Input.BeginTextInput(new TextInputArea(1, 2, 3, 4));
                    scene.name = "Text received: " + Input.snapshot.textInput[0];
                }

                protected override void OnDestroy() => m_request?.Dispose();
            }
            """);
        File.WriteAllText(Path.Combine(project, "Assets", "PlayTestInputProbe.cs"), """
            using InnoEngine.Input;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;

            [StableTypeID("a82b1403-3c9a-44a4-8d02-cc53bf9552d7")]
            public sealed class PlayTestInputProbe : GameSystem
            {
                private GameObject? m_inputMarker;

                protected override void OnUpdate()
                {
                    if ((scene.name == "PlayTest input awaiting press" || scene.name == "Text request opened")
                        && Input.snapshot.IsKeyDown(KeyCode.A))
                    {
                        scene.name = "PlayTest key down";
                        m_inputMarker = scene.CreateObject("PlayTest key down");
                    }
                    else if (m_inputMarker is not null
                             && scene.name == "PlayTest key down"
                             && !Input.snapshot.IsKeyDown(KeyCode.A))
                    {
                        scene.name = "PlayTest key up";
                        m_inputMarker.name = "PlayTest key up";
                    }
                }
            }
            """);
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess owner = editor.Attach("--stdio");

        Guid inputProbeType = await WaitForScriptTypeAsync(owner, editor, "System", "PlayTestInputProbe");
        Guid textEntryType = await WaitForScriptTypeAsync(owner, editor, "System", "TextEntry");
        JsonElement scene = await owner.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(scene);
        object source = Target(scene.GetProperty("data").GetProperty("objects")[0]);
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "inspector/add-system",
                targets = new[] { source },
                arguments = inputProbeType
            })
        );
        JsonElement test = await owner.SendAsync(new
        {
            operation = "execute",
            action = "test/run",
            arguments = new { filter = "PreviewAudio.UsesPreviewAudio" }
        });
        Succeeded(test);
        Assert.Equal("1", test.GetProperty("data").GetProperty("values").GetProperty("passed").GetString());
        JsonElement added = await owner.SendAsync(new
        {
            operation = "execute",
            action = "inspector/add-system",
            targets = new[] { source },
            arguments = textEntryType
        });
        Succeeded(added);
        JsonElement started = await owner.SendAsync(new
        {
            operation = "execute",
            action = "preview/start",
            targets = new[] { source },
            arguments = new { paused = true }
        });
        Succeeded(started);
        object[] targets = [Target(started.GetProperty("data").GetProperty("objects")[0])];
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "preview/render",
                targets,
                arguments = new { pixelWidth = 32, pixelHeight = 32 }
            })
        );
        JsonElement initialOutput = await PreviewSnapshotAsync();
        JsonElement modules = await owner.SendAsync(new
        {
            operation = "query",
            query = "modules/list",
            arguments = initialOutput.GetProperty("id")
        });
        Succeeded(modules);
        Assert.NotEmpty(modules.GetProperty("data").EnumerateArray());
        ulong initialGeneration = initialOutput.GetProperty("outputGeneration").GetUInt64();
        Assert.NotEqual(0UL, initialGeneration);
        _ = await WaitForOutputReadyAsync(initialOutput, initialGeneration);
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets,
                arguments = new { kind = "FocusAcquire", outputGeneration = initialGeneration }
            })
        );
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets,
                arguments = new { kind = "KeyDown", key = "A", outputGeneration = initialGeneration }
            })
        );
        JsonElement resized = await owner.SendAsync(new
        {
            operation = "execute",
            action = "preview/render",
            targets,
            arguments = new { pixelWidth = 64, pixelHeight = 64 }
        });
        Succeeded(resized);
        JsonElement resizedOutput = await PreviewSnapshotAsync();
        ulong resizedGeneration = resizedOutput.GetProperty("outputGeneration").GetUInt64();
        Assert.NotEqual(0UL, resizedGeneration);
        Assert.NotEqual(initialGeneration, resizedGeneration);
        _ = await WaitForOutputReadyAsync(resizedOutput, resizedGeneration);
        JsonElement staleInput = await owner.SendAsync(new
        {
            operation = "execute",
            action = "runtime/input",
            targets,
            arguments = new { kind = "KeyDown", key = "A", outputGeneration = initialGeneration }
        });
        Assert.Equal("Conflict", staleInput.GetProperty("status").GetString());
        Assert.Contains("stale", staleInput.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets,
                arguments = new { kind = "FocusAcquire", outputGeneration = resizedGeneration }
            })
        );
        await StepAndCheckNameAsync("Text request opened");
        JsonElement injected = await owner.SendAsync(new
        {
            operation = "execute",
            action = "runtime/input",
            targets,
            arguments = new { kind = "Text", text = "你好", outputGeneration = resizedGeneration }
        });
        Succeeded(injected);
        await StepAndCheckNameAsync("Text received: 你好");
        Succeeded(await owner.SendAsync(new { operation = "execute", action = "play-mode/enter" }));
        JsonElement playData = await WaitForGameOutputAsync();
        JsonElement elements = await owner.SendAsync(new
        {
            operation = "query",
            query = "ui/elements",
            arguments = playData.GetProperty("sessionID")
        });
        Succeeded(elements);
        Assert.Equal(JsonValueKind.Array, elements.GetProperty("data").ValueKind);
        ulong playGeneration = playData.GetProperty("outputGeneration").GetUInt64();
        if (playGeneration == 0)
        {
            // Without an output there is no generation to address virtual input to; the stated reason is the contract.
            Assert.False(string.IsNullOrWhiteSpace(OutputUnavailableReason(playData)));
            await FinishOwnerAsync();
            return;
        }
        object[] playTargets = [Target(playData.GetProperty("scenes")[0])];
        Succeeded(await owner.SendAsync(new { operation = "execute", action = "play-mode/pause" }));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets = playTargets,
                arguments = new { kind = "FocusAcquire", outputGeneration = playGeneration }
            })
        );
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets = playTargets,
                arguments = new { kind = "KeyDown", key = "A", outputGeneration = playGeneration }
            })
        );
        Succeeded(await owner.SendAsync(new { operation = "execute", action = "play-mode/step" }));
        await AssertGameInputMarkerAsync("PlayTest key down");
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "runtime/input",
                targets = playTargets,
                arguments = new { kind = "KeyUp", key = "A", outputGeneration = playGeneration }
            })
        );
        Succeeded(await owner.SendAsync(new { operation = "execute", action = "play-mode/step" }));
        await AssertGameInputMarkerAsync("PlayTest key up");
        await FinishOwnerAsync();
        return;

        async Task FinishOwnerAsync()
        {
            string stderr = await owner.FinishAsync(expectedExit: 1);
            Assert.False(
                stderr.Contains("Exception", StringComparison.OrdinalIgnoreCase),
                $"Unexpected CLI exception: {stderr}"
            );
            Assert.False(
                stderr.Contains("dispose", StringComparison.OrdinalIgnoreCase),
                $"Unexpected CLI disposal diagnostic: {stderr}"
            );
            Assert.False(
                stderr.Contains("retirement", StringComparison.OrdinalIgnoreCase),
                $"Unexpected CLI retirement diagnostic: {stderr}"
            );
            Assert.False(
                stderr.Contains("cleanup", StringComparison.OrdinalIgnoreCase),
                $"Unexpected CLI cleanup diagnostic: {stderr}"
            );
        }

        static string? OutputUnavailableReason(JsonElement data)
            => data.TryGetProperty("outputUnavailableReason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String
               ? reason.GetString()
               : null;

        async Task<JsonElement> WaitForGameOutputAsync()
        {
            // Play can acknowledge entry before the compositor installs the first worker frame.
            Stopwatch elapsed = Stopwatch.StartNew();
            while (true)
            {
                JsonElement response = await owner.SendAsync(new { operation = "query", query = "play-mode/state" });
                Succeeded(response);
                JsonElement data = response.GetProperty("data");
                if (data.TryGetProperty("failure", out JsonElement failure) && failure.ValueKind == JsonValueKind.String)
                {
                    Assert.Fail($"Play failed before the first Game output: {failure.GetString()}");
                }
                if (data.GetProperty("outputGeneration").GetUInt64() != 0 || OutputUnavailableReason(data) is not null)
                {
                    return data;
                }
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(30))
                {
                    RetainEditorFailure(editor);
                    await RetainEditorLogsAsync(editor);
                    throw new TimeoutException($"Game output stayed unavailable for {elapsed.Elapsed}: {data.GetRawText()}");
                }
                await Task.Delay(50);
            }
        }

        async Task AssertGameInputMarkerAsync(string expectedName)
        {
            JsonElement objects = default;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                objects = await owner.SendAsync(
                    new { operation = "query", query = "scene/objects", targets = playTargets }
                );
                Succeeded(objects);
                if (objects.GetProperty("data").EnumerateArray().Any(item => (
                        item.GetProperty("name").GetString() == expectedName
                    ))
                ) {
                    return;
                }
                await Task.Delay(25);
            }
            Assert.True(
                false,
                $"The loaded Game did not expose its {expectedName} input marker: {objects.GetRawText()}"
            );
        }

        async Task<JsonElement> PreviewSnapshotAsync()
        {
            JsonElement snapshots = await owner.SendAsync(new { operation = "query", query = "play/previews" });
            Succeeded(snapshots);
            return Assert.Single(snapshots.GetProperty("data").EnumerateArray());
        }

        async Task<JsonElement> WaitForOutputReadyAsync(
            JsonElement snapshot,
            ulong expectedGeneration
        ) {
            for (int attempt = 0; attempt < 20 && !snapshot.GetProperty("outputReady").GetBoolean(); attempt++)
            {
                await Task.Delay(25);
                snapshot = await PreviewSnapshotAsync();
                Assert.Equal(expectedGeneration, snapshot.GetProperty("outputGeneration").GetUInt64());
            }
            Assert.True(snapshot.GetProperty("outputReady").GetBoolean());
            return snapshot;
        }

        async Task StepAndCheckNameAsync(string expected)
        {
            Succeeded(await owner.SendAsync(new { operation = "execute", action = "preview/step", targets }));
            JsonElement snapshots = await owner.SendAsync(new { operation = "query", query = "play/previews" });
            Succeeded(snapshots);
            Assert.Equal(expected, Assert.Single(snapshots.GetProperty("data").EnumerateArray()).GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task FormalScriptInitializerRunsIndependentPreviewsAndDisconnectReleasesOnlyItsOwner()
    {
        string project = Path.Combine(m_root, "PreviewProject");
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Editor"));
        File.WriteAllText(Path.Combine(project, "Assets", "Counter.cs"), """
            using InnoEngine.Reflection;
            using InnoEngine.Scene;
            using InnoEngine.Storage;

            [StableTypeID("e047491a-0f28-4850-b8bc-1df533efef60")]
            public sealed class PreviewCounter : GameSystem
            {
                protected override void OnUpdate()
                {
                    int value = int.Parse(scene.name.Split(':')[0]) + 1;
                    var key = new StorageKey("counter");
                    byte[]? previous = Storage.ReadAsync(key).GetAwaiter().GetResult();
                    Storage.WriteAsync(key, new byte[] { (byte)value }).GetAwaiter().GetResult();
                    scene.name = value + ":" + (previous is null ? "empty" : previous[0].ToString());
                }
            }
            """);
        File.WriteAllText(Path.Combine(project, "Assets", "Editor", "Initializer.editor.cs"), """
            using System;
            using InnoEditor.PlayMode;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;

            [StableTypeID("273cd179-c3a8-4490-9231-f863d623d6fa")]
            public sealed class PreviewInitializer : EditorPreviewInitializer
            {
                protected override void Initialize(GameScene scene, ReadOnlyMemory<byte> initialState)
                    => scene.name = initialState.Span[0].ToString();
            }
            """);
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using CliProcess owner = editor.Attach("--stdio");
        Guid counterType = await WaitForScriptTypeAsync(owner, editor, "System", "PreviewCounter");
        JsonElement scene = await owner.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(scene);
        object source = Target(scene.GetProperty("data").GetProperty("objects")[0]);
        string add = ArgumentContract(await owner.SendAsync(new { operation = "describe", action = "inspector/add-system" }));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "inspector/add-system",
                targets = new[] { source },
                argumentContract = add,
                arguments = counterType
            })
        );
        string start = ArgumentContract(await owner.SendAsync(new { operation = "describe", action = "preview/start" }));
        object Request(byte value)
            => new
            {
                operation = "execute",
                action = "preview/start",
                targets = new[] { source },
                argumentContract = start,
                arguments = new { initializer = "273cd179-c3a8-4490-9231-f863d623d6fa", initialState = new byte[] { value }, paused = true }
            };
        JsonElement one = await owner.SendAsync(Request(2));
        Succeeded(one);
        object first = Target(one.GetProperty("data").GetProperty("objects")[0]);
        await using (CliProcess attached = editor.Attach("--stdio"))
        {
            JsonElement two = await attached.SendAsync(Request(8));
            Succeeded(two);
            object second = Target(two.GetProperty("data").GetProperty("objects")[0]);
            Succeeded(await attached.SendAsync(new { operation = "execute", action = "preview/step", targets = new[] { second } }));
            Succeeded(await owner.SendAsync(new { operation = "execute", action = "preview/step", targets = new[] { first } }));
            JsonElement snapshots = await owner.SendAsync(new { operation = "query", query = "play/previews" });
            Succeeded(snapshots);
            string?[] names = snapshots
                .GetProperty("data")
                .EnumerateArray()
                .Select(value => value.GetProperty("name").GetString())
                .OrderBy(value => value)
                .ToArray();
            Assert.Equal(new[] { "3:empty", "9:empty" }, names);
            await attached.FinishAsync();
        }
        JsonElement remaining = default;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            remaining = await owner.SendAsync(new { operation = "query", query = "play/previews" });
            Succeeded(remaining);
            if (remaining.GetProperty("data").GetArrayLength() == 1)
            {
                break;
            }
            await Task.Delay(10);
        }
        Assert.Equal("3:empty", Assert.Single(remaining.GetProperty("data").EnumerateArray()).GetProperty("name").GetString());
        Succeeded(await owner.SendAsync(new { operation = "execute", action = "preview/step", targets = new[] { first } }));
        string capture = ArgumentContract(await owner.SendAsync(new { operation = "describe", action = "preview/capture" }));
        string image = Path.Combine(m_root, "Captures", "preview.png");
        JsonElement captured = await owner.SendAsync(new
        {
            operation = "execute",
            action = "preview/capture",
            targets = new[] { first },
            argumentContract = capture,
            arguments = new { path = image }
        });
        // A project without a rendering plugin cannot produce a Preview image.
        Assert.Equal("Unavailable", captured.GetProperty("status").GetString());
        Assert.Contains("No rendering-model contributor", captured.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.False(File.Exists(image));
        JsonElement scenes = await owner.SendAsync(new { operation = "query", query = "scene/scenes" });
        Succeeded(scenes);
        Assert.DoesNotContain(scenes.GetProperty("data").EnumerateArray(), value => value.GetProperty("name").GetString()!.Contains(':'));
        // A stdio session exits with the worst status it reported, so the refused capture yields one.
        await owner.FinishAsync(expectedExit: 1);
    }
}
