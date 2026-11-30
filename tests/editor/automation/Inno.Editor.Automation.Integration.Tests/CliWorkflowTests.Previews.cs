using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Editor.Automation.Integration.Tests;

public sealed partial class CliWorkflowTests
{
    [Fact]
    public async Task FormalScriptInitializerRunsIndependentPreviewsAndDisconnectReleasesOnlyItsOwner()
    {
        string project = Path.Combine(m_root, "PreviewProject");
        string discovery = Path.Combine(m_root, "Sessions");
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
        await using var owner = new CliProcess(
            "--headless",
            "run",
            "--project",
            project,
            "--discovery",
            discovery,
            "--dotnet",
            CliProcess.dotnet,
            "--stdio"
        );
        JsonElement scene = await owner.SendAsync(new { operation = "execute", action = "scene/create-scene" });
        Succeeded(scene);
        Guid session = scene.GetProperty("sessionID").GetGuid();
        object source = Target(scene.GetProperty("data").GetProperty("objects")[0]);
        string add = ArgumentContract(await owner.SendAsync(new { operation = "describe", action = "inspector/add-system" }));
        Succeeded(
            await owner.SendAsync(new
            {
                operation = "execute",
                action = "inspector/add-system",
                targets = new[] { source },
                argumentContract = add,
                arguments = "e047491a-0f28-4850-b8bc-1df533efef60"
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
        await using (var attached = new CliProcess("attach", "--session", session.ToString("D"), "--discovery", discovery, "--stdio"))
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
        // The headless Editor renders through the platform GPU path; a project without a rendering plugin explains why
        // its preview has no image instead of writing an empty one.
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
