using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using Inno.Plugins;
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
        using var execution = new PluginExecutionFixture(fixture);
        execution.Publish(compiled, "input");
        reload.Dispose();
        CompleteUnloadVerification(reload);
    }
}
