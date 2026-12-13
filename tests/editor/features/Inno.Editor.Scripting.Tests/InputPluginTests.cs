using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Input.Runtime;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class InputPluginTests : ScriptingPipelineFixture
{
    private const string SOURCE = """
        using System;
        using InnoEngine.Input;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;

        [StableTypeID("78d4b29e-2c95-4f8a-83c5-0b1ed60ce008")]
        public sealed class InputSystem : GameSystem
        {
            private TextInputSession? m_text;

            protected override void OnDestroy() => m_text?.Dispose();

            protected override void Start()
            {
                InputSnapshot frame = Input.snapshot;
                if (frame.composition?.text != "later" || frame.textInput[0] != "你好"
                    || frame.changes[1].kind != InputChangeKind.TextCommitted || frame.WasKeyPressed(KeyCode.Enter))
                    throw new InvalidOperationException("Text ownership or ordering was lost.");
                var controls = new Gamepad();
                InputDeviceState controller = frame.devices[0];
                if (controller.typeID != Gamepad.TYPE_ID || controls.GetValue(controller, GamepadControl.South) != 1
                    || frame.deviceChanges[1].controlID != controls.GetControlID(GamepadControl.South))
                    throw new InvalidOperationException("The standard device did not reach the plugin.");
                m_text = Input.BeginTextInput(new TextInputArea(4f, 8f, 1f, 18f));
                m_text.Update(new TextInputArea(6f, 8f, 1f, 18f));
                scene.name = "input ready";
            }
        }
        """;

    [Fact]
    public void InstalledRuntimePluginReadsCompositionAndStandardDeviceContracts()
    {
        using var fixture = new ScriptingFixture((
            root,
            serialization
        ) => WritePluginPackage(
            root,
            "input.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.input", displayName = "Input contracts" },
            new Dictionary<string, byte[]>
            {
                ["Assets/InputSystem.cs"] = Encoding.UTF8.GetBytes(SOURCE),
                ["Assets/InputSystem.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
            }
        ));
        ScriptCompilationResult deployment = fixture.CompileRuntimeDeployment();
        Assert.True(deployment.success, FormatDiagnostics(deployment));
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        Assert.Equal("input ready", RunPlugin(fixture));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string RunPlugin(ScriptingFixture fixture)
    {
        using var input = new EventInputSource(1, supportsTextInput: true);
        using RuntimeSession session = fixture.host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createSubsystems = owner => [new RuntimeSubsystemBinding<InputRuntime>(
                _ => new InputRuntime(input.CreateBackend(), owner.identities, owner.events)
            )]
        });
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = SceneManager.LoadNewScene("input");
        scene.AddSystem(fixture.ResolveActiveType("InputSystem"));
        input.ProcessEvent(new TextCompositionEvent(1, new TextComposition("ni")));
        input.ProcessEvent(new TextInputEvent(1, "你好"));
        input.ProcessEvent(new TextCompositionEvent(1, new TextComposition("later")));
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.Enter, isTextInput: true));
        Guid gamepad = Guid.NewGuid();
        input.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        input.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        session.Tick(0.01f);
        Assert.Equal(new TextInputArea(6f, 8f, 1f, 18f), input.textInputRequest!.area);
        return scene.name;
    }
}
