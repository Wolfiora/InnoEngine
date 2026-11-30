using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Xunit.Abstractions;
using Inno.Assets;
using Inno.Core.Diagnostics;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Plugins;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.Testing.Scripting;

namespace Inno.Editor.Scripting.Tests;

public sealed class ActivationDiagnosticPluginTests : ScriptingPipelineFixture
{
    private static readonly Guid BEHAVIOR_TYPE = Guid.Parse("0914340a-a20d-4a16-8b85-82921f5c214f");
    private static readonly Guid OTHER_TYPE = Guid.Parse("b545c4bd-f69b-4070-a950-454c59bb6a94");
    private static readonly Guid DRAWER_TYPE = Guid.Parse("d4948663-8660-4b52-9651-454a98320202");

    private readonly ITestOutputHelper m_output;

    public ActivationDiagnosticPluginTests(ITestOutputHelper output)
    {
        m_output = output;
    }

    [Fact]
    public void RejectedInstalledDrawerCorrelatesOnlyItsOwnMissingTypesAndDoesNotPinRetiredCode()
    {
        using var fixture = new ScriptingFixture((
            root,
            serialization
        ) =>
        {
            Install(root, serialization, bad: false);
            WritePluginPackage(
                root,
                "other.iplugin",
                serialization,
                new PluginManifest { pluginId = "tests.other", displayName = "Unrelated plugin" },
                new Dictionary<string, byte[]>
                {
                    ["Assets/Other.cs"] = Encoding.UTF8.GetBytes($$"""
                        using InnoEngine.Reflection;
                        using InnoEngine.Scene;
                        [StableTypeID("{{OTHER_TYPE:D}}")]
                        public sealed class OtherBehavior : GameBehavior { }
                        """),
                    ["Assets/Other.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
                }
            );
        });
        try
        {
            var reloads = new EditorReloadCoordinator();
            using ScriptReloadHost reload = fixture.CreateReloadHost(reloads);
            CompileAndApply(fixture, reload);
            using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime(reloads);
            runtime.Start();
            using IDisposable execution = fixture.editorSession.EnterExecutionScope();
            using var drawers = new PropertyDrawerRegistry(runtime.interactions, fixture.host.types, fixture.host.serialization, []);
            _ = drawers.Resolve(typeof(int));
            GameScene scene = fixture.editorSession.scenes.LoadNewScene("Activation diagnostics");
            (GameObject owner, Guid componentID, WeakReference original) = CreateComponent(fixture, scene, "ActivationBehavior");
            (GameObject other, Guid otherID, _) = CreateComponent(fixture, scene, "OtherBehavior");

            Install(fixture.projectRoot, fixture.host.serialization, bad: true);
            Assert.True(fixture.RefreshPlugins());
            CompileCandidate(fixture, reload);
            Diagnostic failedReplacement = RejectCandidate(fixture, reload, runtime.interactions);
            CompleteUnloadVerification(reload);
            AssertComponent(owner, componentID, missing: false);
            Assert.True(original.IsAlive);
            Assert.Equal(DRAWER_TYPE, failedReplacement.origin!.contributionID);

            File.Delete(Path.Combine(fixture.projectRoot, "Plugins", "activation.iplugin"));
            File.Delete(Path.Combine(fixture.projectRoot, "Plugins", "other.iplugin"));
            Assert.True(fixture.RefreshPlugins());
            CompileAndApply(fixture, reload);
            CompleteUnloadVerification(reload);
            Assert.False(original.IsAlive);
            AssertComponent(owner, componentID, missing: true);
            AssertComponent(other, otherID, missing: true);
            Assert.Empty(runtime.interactions.GetDiagnosticsForType(BEHAVIOR_TYPE));

            Install(fixture.projectRoot, fixture.host.serialization, bad: true);
            Assert.True(fixture.RefreshPlugins());
            CompileCandidate(fixture, reload);
            Diagnostic failure = RejectCandidate(fixture, reload, runtime.interactions);
            CompleteUnloadVerification(reload);
            Assert.Equal("tests.activation", failure.origin!.providerID);
            Assert.Equal("Plugin.tests.activation", failure.origin.ownerID);
            Assert.Contains(BEHAVIOR_TYPE, failure.origin.relatedTypeIDs);
            Assert.DoesNotContain(OTHER_TYPE, failure.origin.relatedTypeIDs);
            Assert.Empty(runtime.interactions.GetDiagnosticsForType(OTHER_TYPE));
            Assert.Equal(Path.Combine(fixture.projectRoot, "Plugins", "activation.iplugin"), failure.location!.Value.sourcePath);
            Assert.Contains("UnavailableDrawerService", failure.message);
            Assert.Contains("unavailable service", failure.message);
            AssertComponent(owner, componentID, missing: true);
            AssertComponent(other, otherID, missing: true);

            File.Delete(Path.Combine(fixture.projectRoot, "Plugins", "activation.iplugin"));
            _ = fixture.RefreshPlugins();
            CompileCandidate(fixture, reload);
            _ = reload.ApplyPendingReload();
            CompleteUnloadVerification(reload);
            Assert.Empty(runtime.interactions.GetDiagnosticsForType(BEHAVIOR_TYPE));

            Install(fixture.projectRoot, fixture.host.serialization, bad: false);
            Assert.True(fixture.RefreshPlugins());
            CompileAndApply(fixture, reload);
            CompleteUnloadVerification(reload);
            AssertComponent(owner, componentID, missing: false);
            AssertComponent(other, otherID, missing: true);
            Assert.Empty(runtime.interactions.GetDiagnosticsForType(BEHAVIOR_TYPE));
            Assert.Equal("tests.activation", failure.origin.providerID);
            Assert.NotEqual(Guid.Empty, failure.id);
        }
        catch (Exception exception)
        {
            m_output.WriteLine(exception.ToString());
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Diagnostic RejectCandidate(
        ScriptingFixture fixture,
        ScriptReloadHost reload,
        IEditorQueries queries
    ) {
        Exception? failure = Record.Exception(() => reload.ApplyPendingReload());
        Assert.NotNull(failure);
        Assert.Contains("activate Inspector drawer", failure.ToString());
        Diagnostic diagnostic = Assert.Single(queries.GetDiagnosticsForType(BEHAVIOR_TYPE)).diagnostic;
        fixture.RejectPluginCandidate();
        return diagnostic;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (GameObject, Guid, WeakReference) CreateComponent(
        ScriptingFixture fixture,
        GameScene scene,
        string name
    ) {
        GameObject owner = scene.CreateObject(name);
        GameComponent component = owner.AddComponent(fixture.ResolveActiveType(name));
        return (owner, component.identity.persistentID, new WeakReference(component.GetType()));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertComponent(
        GameObject owner,
        Guid componentID,
        bool missing
    ) {
        GameComponent component = owner.GetComponents().Single(value => value is not Transform);
        Assert.Equal(componentID, component.identity.persistentID);
        Assert.Equal(missing, component is MissingGameComponent);
    }

    private static void CompileCandidate(
        ScriptingFixture fixture,
        ScriptReloadHost reload
    ) {
        ScriptCompilationResult compilation = fixture.CompilePendingPluginReload(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
    }

    private static void CompileAndApply(
        ScriptingFixture fixture,
        ScriptReloadHost reload
    ) {
        CompileCandidate(fixture, reload);
        Assert.True(reload.ApplyPendingReload());
    }

    private static void Install(
        string root,
        SerializationRegistry serialization,
        bool bad
    ) => WritePluginPackage(
        root,
        "activation.iplugin",
        serialization,
        new PluginManifest { pluginId = "tests.activation", displayName = "Activation diagnostics" },
        new Dictionary<string, byte[]>
        {
            ["Assets/Behavior.cs"] = Encoding.UTF8.GetBytes($$"""
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                [StableTypeID("{{BEHAVIOR_TYPE:D}}")]
                public sealed class ActivationBehavior : GameBehavior { }
                """),
            ["Assets/Behavior.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.Parse("da733130-f7f5-44c3-b27a-0dbf5096dc20")),
            ["Assets/Editor.imeta"] = serialization.Serialize(new ScriptingAssetSourceMeta
            {
                persistentId = Guid.Parse("6b401da6-dc9e-4816-8ba0-005bc3ec6712"),
                sourceKind = (int)AssetSourceKind.Directory
            }),
            ["Assets/Editor/Drawer.editor.cs"] = Encoding.UTF8.GetBytes($$"""
                using System;
                using InnoEngine.Reflection;
                using InnoEditor.Inspection.ImGui;
                public sealed class UnavailableDrawerService { }
                [StableTypeID("{{DRAWER_TYPE:D}}")]
                [PropertyDrawer(typeof(ActivationBehavior))]
                public sealed class ActivationDrawer : IPropertyDrawer
                {
                    public ActivationDrawer({{(bad ? "UnavailableDrawerService unavailable" : string.Empty)}}) { }
                    public void Draw(PropertyDrawContext context) { }
                }
                """),
            ["Assets/Editor/Drawer.editor.cs.imeta"] = CreateScriptSourceMeta(
                serialization,
                Guid.Parse("18473ed8-e0ec-4aa0-9a9c-a37fd42fa584")
            )
        }
    );
}
