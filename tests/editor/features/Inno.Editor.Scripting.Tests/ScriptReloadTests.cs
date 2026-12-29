using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Assets;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Automation;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptReloadTests : ScriptingPipelineFixture
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    private readonly EditorTextLanguages m_editorTextLanguages = new();

    [Fact]
    public void StartupStateSavePreservesPanelsThatLoadWithScripts()
    {
        const string PANEL_ID = "tests.restored-panel";
        m_fixture.Write("Editor/RestoredPanel.editor.cs", $$"""
            using InnoEditor.Authoring;

            public sealed class RestoredPanel : IAuthoringPanel
            {
                public AuthoringPanel panel => new("{{PANEL_ID}}", "Restored Panel", false, ["Worker content"]);
            }
            """);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.context.SetLayoutSection("Panels", new Dictionary<string, string> { [PANEL_ID] = "true" });
        runtime.Start();
        runtime.Update(new EditorFrame());
        Assert.DoesNotContain(runtime.interactions.GetPanels(), panel => panel.id == PANEL_ID);

        ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        Assert.True(reload.ApplyPendingReload());
        EditorPanelSnapshot restored = Assert.Single(runtime.interactions.GetPanels(), panel => panel.id == PANEL_ID);
        Assert.True(restored.isOpen);
        Assert.True(runtime.interactions.For("editor/global").Execute("editor/close-panel", PANEL_ID).succeeded);
        runtime.Flush();
        runtime.SaveState();
        Assert.True(runtime.context.TryGetLayoutSection("Panels", out IReadOnlyDictionary<string, string> panels));
        Assert.Equal("false", panels[PANEL_ID]);
    }

    [Fact]
    public void TextAnalysisCacheFollowsProviderReplacementAndRetirementAtTheSameRevision()
    {
        const string SOURCE = "Editor/TextProvider.editor.cs";
        m_fixture.Write(SOURCE, TextProvider("First"));
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.Start();

        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "tests.cache",
            "Test.txt",
            string.Empty,
            false,
            false,
            string.Empty
        );
        var cache = new EditorTextAnalysisCache();
        Assert.Equal("First", ReadLanguageDisplayName(runtime.interactions, snapshot.languageID));
        Assert.True(cache.Update(runtime.interactions, snapshot));
        Assert.Equal("First", Assert.Single(cache.analysis!.symbols).name);
        Assert.False(cache.Update(runtime.interactions, snapshot));

        m_fixture.Write(SOURCE, TextProvider("Replacement"));
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.True(cache.Update(runtime.interactions, snapshot));
        Assert.Equal("Replacement", Assert.Single(cache.analysis!.symbols).name);
        Assert.Equal("Replacement", ReadLanguageDisplayName(runtime.interactions, snapshot.languageID));
        CompleteUnloadVerification(reload);

        m_fixture.Write(SOURCE, string.Empty);
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.True(cache.Update(runtime.interactions, snapshot));
        Assert.Null(cache.analysis);
        Assert.Null(ReadLanguageDisplayName(runtime.interactions, snapshot.languageID));
        CompleteUnloadVerification(reload);
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    public void SuccessfulReloadActivatesCandidateAndFailedCompilationRetainsIt()
    {
        m_fixture.WriteVersionedBehavior(1);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult firstResult = m_fixture.CompilePending(reload);
        Assert.True(firstResult.success, FormatDiagnostics(firstResult));
        Assert.True(reload.ApplyPendingReload());
        using Process active = Process.GetProcessById(reload.authoring.processID!.Value);
        Assert.NotEqual(Environment.ProcessId, active.Id);
        AuthoringType initial = Assert.Single(reload.authoring.manifest!.types, type => type.name == "VersionedBehavior");
        Assert.DoesNotContain(m_fixture.host.types.current.types, type => type.stableID == initial.id);
        m_fixture.Write("VersionedBehavior.cs", "using InnoEngine.Scene; public sealed class VersionedBehavior : GameBehavior {");
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        Assert.False(reload.ApplyPendingReload());
        Assert.False(active.HasExited);
        Assert.Equal(active.Id, reload.authoring.processID);
        Assert.Same(firstResult, reload.activeCompilation);

        m_fixture.WriteVersionedBehavior(2);
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(active.HasExited);
        Assert.NotEqual(active.Id, reload.authoring.processID);
        Assert.Same(replacement, reload.activeCompilation);
        Assert.Contains(reload.authoring.manifest!.types, type => type.id == initial.id);
    }

    [Fact]
    public void ConflictingElementEditorsRejectOnlyTheCandidateGeneration()
    {
        m_fixture.WriteVersionedBehavior(1);
        m_fixture.Write("Editor/Fields.editor.cs", """
            using InnoEditor.Assets;

            [ElementPropertyEditor(typeof(VersionedBehavior))]
            public sealed class Fields : IElementPropertyEditor
            {
                public void Edit(InspectorContext context) {}
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        int worker = reload.authoring.processID!.Value;
        AuthoringManifest active = reload.authoring.manifest!;
        AuthoringType target = Assert.Single(active.types, type => type.name == "VersionedBehavior");
        Assert.True(target.hasPropertyEditor);

        m_fixture.Write("Editor/Detached.editor.cs", """
            using InnoEditor.Assets;

            [ElementEditor(typeof(VersionedBehavior))]
            public sealed class Detached : IElementEditor
            {
                public Detached() => throw new System.InvalidOperationException("Activated before validation.");
                public AssetEditorPage Edit(
                    AssetEditorFrame frame,
                    object element
                ) => new([]);
            }
            """);
        ScriptCompilationResult candidate = m_fixture.CompilePending(reload);
        Assert.True(candidate.success, FormatDiagnostics(candidate));
        InvalidOperationException failure = Assert.ThrowsAny<InvalidOperationException>(() => reload.ApplyPendingReload());
        Assert.Contains("VersionedBehavior", failure.Message);
        Assert.Contains("Fields", failure.Message);
        Assert.Contains("Detached", failure.Message);
        Assert.Equal(worker, reload.authoring.processID);
        AuthoringManifest retained = reload.authoring.manifest!;
        Assert.Equal(active.revision, retained.revision);
        Assert.True(Assert.Single(retained.types, type => type.id == target.id).hasPropertyEditor);
    }

    [Fact]
    public void EditorSourceChangeRetiresTheWholeProjectAuthoringGeneration()
    {
        m_fixture.WriteVersionedBehavior(1);
        m_fixture.Write("Editor/GenericPresentation.editor.cs", """
            public class GenericPresentation<T> { public int version => 1; }
            public sealed class ProjectPresentation : GenericPresentation<VersionedBehavior> { }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        using Process previous = Process.GetProcessById(reload.authoring.processID!.Value);
        AuthoringManifest manifest = reload.authoring.manifest!;
        Assert.Contains(manifest.types, type => type.name == "VersionedBehavior");
        Assert.Contains(manifest.types, type => type.name == "ProjectPresentation");
        m_fixture.Write("Editor/GenericPresentation.editor.cs", """
            public class GenericPresentation<T> { public int version => 2; }
            public sealed class ProjectPresentation : GenericPresentation<VersionedBehavior> { }
            """);
        ScriptCompilationResult candidate = m_fixture.CompilePending(reload);
        Assert.True(candidate.success, FormatDiagnostics(candidate));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.NotEqual(previous.Id, reload.authoring.processID);
        Assert.True(reload.authoring.manifest!.revision > manifest.revision);
        Assert.Equal(manifest.types.Select(type => type.id), reload.authoring.manifest.types.Select(type => type.id));
    }

    [Fact]
    public void InstalledMixedScopePluginsResolveUpstreamEditorTypes()
    {
        using var fixture = new ScriptingFixture(Install);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());

        Assert.Contains(reload.authoring.manifest!.types, type => type.name == "ConsumerView");
        Assert.All(reload.authoring.manifest.types, fact =>
            Assert.DoesNotContain(fixture.host.types.current.types, type => type.stableID == fact.id));

        static void Install(
            string root,
            SerializationRegistry serialization
        ) {
            Write(
                "tests.shared",
                [],
                "public class SharedRuntime { }",
                "public class SharedView<T> { public int version => 1; }"
            );
            Write(
                "tests.consumer",
                ["tests.shared"],
                "public sealed class ConsumerRuntime : SharedRuntime { }",
                "public sealed class ConsumerView : SharedView<ConsumerRuntime> { }"
            );

            void Write(
                string id,
                string[] dependencies,
                string runtime,
                string editor
            ) => WritePluginPackage(
                root,
                id + ".iplugin",
                serialization,
                new PluginManifest { pluginId = id, displayName = id, dependencies = dependencies },
                new Dictionary<string, byte[]>
                {
                    ["Assets/Runtime.cs"] = Encoding.UTF8.GetBytes(runtime),
                    ["Assets/Runtime.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid()),
                    ["Assets/View.editor.cs"] = Encoding.UTF8.GetBytes(editor),
                    ["Assets/View.editor.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
                }
            );
        }
    }

    [Fact]
    public void IsolatedModuleCanQueryAndEditThePresentedSceneThroughSharedHistory()
    {
        m_fixture.Write("Rename.editor.cs", """
            using System.Linq;
            using System.Threading.Tasks;
            using InnoEditor.Interactions;
            using InnoEditor.Scene;
            using InnoEngine.Mathematics;
            using InnoEngine.Scene;

            [EditorModule("test.rename")]
            public sealed class Rename : EditorModule
            {
                protected override void OnStart(EditorContext context)
                    => _ = RenameAsync(context.modules.Get<SceneQueries>(), context.modules.Get<SceneEdits>());

                private async Task RenameAsync(SceneQueries queries, SceneEdits edits)
                {
                    var scene = (await queries.GetScenesAsync()).Single();
                    var item = (await queries.GetObjectsAsync(scene.reference)).Single();
                    var match = await queries.GetSelectedComponentAsync<Transform>();
                    var fields = await queries.ReadFieldsAsync(match, ["localPosition", "localScale"]);
                    if (match.component.parent != item.reference || !fields["localPosition"].canRead
                        || fields["localScale"].target != match.component.reference) return;
                    var result = await edits.SetPropertiesAsync(
                        edits.Assign(fields["localPosition"], new Vector3(1, 2, 3)),
                        edits.Assign(fields["localScale"], new Vector3(4, 5, 6))
                    );
                    if (!result.succeeded) return;
                    var updated = await queries.ReadFieldsAsync(match, ["localPosition"]);
                    using var gesture = edits.BeginPropertyEdit(updated["localPosition"]);
                    if (!(await gesture.UpdateAsync(new Vector3(7, 8, 9))).succeeded) return;
                    try
                    {
                        await gesture.CommitAsync();
                        return;
                    }
                    catch (System.InvalidOperationException)
                    {
                        try
                        {
                            await queries.ReadFieldsAsync(match, ["localPosition"]);
                        }
                        catch (System.InvalidOperationException)
                        {
                            await edits.RenameAsync(item.reference, "From module");
                        }
                    }
                }
            }
            """);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        using IDisposable scope = m_fixture.editorSession.EnterExecutionScope();
        GameObject owner = m_fixture.editorSession.scenes.LoadNewSceneAdditive().CreateObject("Before");
        runtime.interactions.SetSelection(owner);
        IScriptCompilationTicket ticket = runtime.context.modules.Get<IEditorScriptCompilation>().RequestCompilation();
        PumpEditorUntil(m_fixture, runtime, () => ticket.isCompleted, () => ticket.status, timeoutMilliseconds: 60_000);
        Assert.True(ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
        PumpEditorUntil(m_fixture, runtime, () => owner.transform.localPosition.x == 7, () => owner.name);
        Assert.Equal(6f, owner.transform.localScale.z);
        // Re-selecting the same object still invalidates its earlier selection sample.
        runtime.interactions.SetSelection(null);
        runtime.interactions.SetSelection(owner);
        PumpEditorUntil(m_fixture, runtime, () => owner.name == "From module", () => owner.name);
        Assert.Equal(1f, owner.transform.localPosition.x);
        Assert.True(runtime.context.history.Undo().succeeded);
        Assert.Equal("Before", owner.name);
        Assert.True(runtime.context.history.Undo().succeeded);
        Assert.Equal(0f, owner.transform.localPosition.x);
        Assert.Equal(1f, owner.transform.localScale.z);
        Assert.True(runtime.context.history.Redo().succeeded);
        Assert.Equal(1f, owner.transform.localPosition.x);
        Assert.Equal(6f, owner.transform.localScale.z);
        RetireAuthoring(runtime);
    }

    [Fact]
    public async Task ScriptActivationPreservesLoadedSceneSourceAndContent()
    {
        m_fixture.Write("Draft.cs", "internal sealed class Draft { }");
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        using IDisposable scope = m_fixture.editorSession.EnterExecutionScope();
        IEditorSceneWorkspace workspace = runtime.context.modules.Get<IEditorSceneWorkspace>();
        SceneEdits edits = runtime.context.modules.Get<SceneEdits>();
        GameScene scene = m_fixture.editorSession.scenes.LoadNewSceneAdditive("Source Scene");
        Guid sceneID = scene.identity.persistentID;
        Guid objectID = scene.CreateObject().identity.persistentID;
        string file = workspace.Save(scene, string.Empty);
        AssetPath path = AssetPath.Project(file);
        SceneAsset asset = m_fixture.assets.Load<SceneAsset>(path);
        Guid assetID = asset.identity.persistentID;
        byte[] payload = asset.runtimePayload.ToArray();
        Assert.NotEmpty(payload);

        IScriptCompilationTicket ticket = runtime.context.modules.Get<IEditorScriptCompilation>().RequestCompilation();
        PumpEditorUntil(m_fixture, runtime, () => ticket.isCompleted, () => ticket.status, timeoutMilliseconds: 60_000);
        Assert.True(ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
        m_fixture.Rescan();

        Assert.Same(asset, m_fixture.assets.Load<SceneAsset>(assetID));
        Assert.Equal(path, asset.assetPath);
        Assert.Equal(payload, asset.runtimePayload.ToArray());
        Assert.False(workspace.IsDirty(scene));
        Guid addedID = scene.CreateObject().identity.persistentID;
        Assert.Equal(file, workspace.Save(scene, string.Empty));
        Assert.Equal(assetID, m_fixture.assets.Load<SceneAsset>(path).identity.persistentID);
        SceneQueries queries = runtime.context.modules.Get<SceneQueries>();
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))
        );
        Assert.Equal(SceneEditStatus.Applied, (await edits.CloseSceneAsync(snapshot)).status);
        GameScene reopened = workspace.Open(asset.assetPath.ToString());
        Assert.Equal(sceneID, reopened.identity.persistentID);
        Assert.Contains(reopened.GetObjects(), item => item.identity.persistentID == objectID);
        Assert.Contains(reopened.GetObjects(), item => item.identity.persistentID == addedID);
        RetireAuthoring(runtime);
    }

    [Fact]
    public async Task DetachedSceneComponentsPreserveHistoryAndIdentityAcrossRemovalAndSchemaChange()
    {
        m_fixture.Write("Note.txt", "CLI note");
        WriteBehavior(string.Empty);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorInteractionHost actions = runtime.interactions;
        Assert.True(actions.TryGetModule(out IEditorScriptCompilation? scripting));
        Assert.True(actions.TryGetModule(out IEditorAuthoring? extension));
        Compile();
        ScriptAuthoringSession session = extension!.authoring;
        AuthoringType declaration = Assert.Single(session.manifest!.types, type => type.name == "ReloadableBehavior");
        using IDisposable scope = m_fixture.editorSession.EnterExecutionScope();
        GameScene scene = m_fixture.editorSession.scenes.LoadNewSceneAdditive("Reload Test");
        GameObject owner = scene.CreateObject();
        EditorActionResult added = actions.Execute(
            actions.CreateRequest(SceneActionIDs.ADD_COMPONENT, new TypeRef(declaration.id), [EditorObjectReference.Capture(owner)])
        );
        Assert.True(added.succeeded, added.message);
        MissingGameBehavior component = Assert.Single(owner.GetComponents().OfType<MissingGameBehavior>());
        EditorObjectReference target = EditorObjectReference.Capture(component);
        SceneQueries queries = runtime.context.modules.Get<SceneQueries>();
        Assert.True(queries.GetScenes().Single(item => item.reference.persistentID == scene.identity.persistentID).isDirty);
        string token = ReferenceToken(owner);
        string asset = queries.GetAssets().Single(item => item.path.EndsWith("Note.txt", StringComparison.Ordinal)).reference;
        int baseline = actions.GetHistory().undoCount;
        await CheckConditionsAsync(false);
        Assign("detail", "5");
        Assert.Equal("5", queries.GetProperties(target).Single(row => row.inspection.name == "detail").json);
        Assert.True(actions.history.Undo().succeeded);
        using (var gesture = new EditorEditGesture(actions, "Edit script fields"))
        {
            Assign("retained", "19", gesture);
            Assign("retained", "23", gesture);
            await CheckConditionsAsync(true);
            Assign("note", JsonSerializer.Serialize(asset), gesture);
            Assign("reference", token, gesture);
            gesture.Commit();
        }
        Assert.Equal(baseline + 1, actions.GetHistory().undoCount);
        Assert.Equal("23", queries.GetProperties(target).Single(row => row.inspection.name == "retained").json);
        ScenePropertySnapshot uncertain = queries.GetProperties(target).Single(row => row.inspection.name == "summary");
        Assert.True(uncertain.inspection.isVisible);
        Assert.True(uncertain.canWrite);
        Assert.Contains("references", uncertain.inspection.tooltip);
        Assert.True(actions.history.Undo().succeeded);
        await CheckConditionsAsync(false);
        Assert.Equal("null", ReferenceValue(target));
        Assert.Equal("7", queries.GetProperties(target).Single(row => row.inspection.name == "retained").json);
        Assert.True(actions.history.Redo().succeeded);
        Assert.Equal(token, ReferenceValue(target));
        Assign("reference", "null");
        Assert.Equal("null", ReferenceValue(target));
        Assert.True(runtime.context.history.Undo().succeeded);
        Assert.Equal(token, ReferenceValue(target));
        byte[] defaults = component.CaptureSerializedState();
        ScenePropertySnapshot retained = queries.GetProperties(target).Single(row => row.inspection.name == "retained");
        ScenePropertyAssignment replacement = runtime.context.modules.Get<SceneEdits>().Assign(retained, 41);
        EditorActionRequest request = actions.CreateRequest(SceneActionIDs.SET_PROPERTY, replacement, [target]);
        Assign("retained", "29");
        int undoCountAfterAssignment = actions.GetHistory().undoCount;
        EditorActionResult conflict = actions.Execute(request);
        Assert.Equal(EditorActionStatus.Conflict, conflict.status);
        Assert.NotNull(conflict.diagnostic);
        Assert.Equal(undoCountAfterAssignment, actions.GetHistory().undoCount);
        Assert.Equal("29", queries.GetProperties(target).Single(row => row.inspection.name == "retained").json);
        Assert.True(actions.history.Undo().succeeded);

        int undoCountBeforeCommand = actions.GetHistory().undoCount;
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            EditorActionResult canceled = actions.Execute(request, cancellation.Token);
            Assert.Equal(EditorActionStatus.Canceled, canceled.status);
            Assert.Equal(undoCountBeforeCommand, actions.GetHistory().undoCount);
        }

        EditorActionResult completed = actions.Execute(request);
        Assert.True(completed.succeeded, completed.message);
        Assert.Equal(undoCountBeforeCommand + 1, actions.GetHistory().undoCount);
        byte[] edited = component.CaptureSerializedState();
        Assert.NotEqual(defaults, edited);
        Assert.Equal(token, ReferenceValue(target));
        Assert.Equal("41", queries.GetProperties(target).Single(row => row.inspection.name == "retained").json);
        Assert.False(actions.Execute(request).accepted);
        Assert.True(runtime.context.history.Undo().succeeded);
        Assert.Equal(defaults, component.CaptureSerializedState());
        Assert.True(runtime.context.history.Redo().succeeded);
        Assert.Equal(edited, component.CaptureSerializedState());

        VerifyCliEdit(runtime, target, component, edited);
        m_fixture.Write("Retiring.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class Retiring : IAuthoringPanel, System.IDisposable
            {
                public AuthoringPanel panel => new("tests.retiring", "Retiring", false, []);

                public void Dispose() => System.Threading.Thread.Sleep(5000);
            }
            """);
        m_fixture.Write("ReloadableBehavior.cs", "public sealed class UnrelatedBehavior { }");
        Compile();
        Assert.DoesNotContain(session.manifest!.types, type => type.id == declaration.id);
        Assert.True(HasMissingDiagnostic());
        Assert.Equal(target, EditorObjectReference.Capture(component));
        Assert.Equal(edited, component.CaptureSerializedState());
        Assert.False(actions.Execute(request).accepted);
        using Process retiring = Process.GetProcessById(session.processID!.Value);
        File.Delete(Path.Combine(m_fixture.projectRoot, "Assets", "Retiring.editor.cs"));
        WriteBehavior("[SerializableProperty] public int added { get; set; } = 2;");
        Compile();
        Assert.Contains(session.manifest!.types, type => type.id == declaration.id);
        Assert.False(HasMissingDiagnostic());
        Assert.Equal(target, EditorObjectReference.Capture(component));
        var element = new AuthoringElement(declaration.id, component.CaptureSerializedState(), new Dictionary<string, string>());
        AuthoringElement restored = Inspect();
        Assert.Equal(edited, restored.properties);
        Assert.Equal("41", restored.values["retained"]);
        Assert.Equal("2", restored.values["added"]);
        Assert.False(actions.Execute(request).accepted);
        Assert.True(runtime.context.history.Undo().succeeded);
        Assert.Equal(defaults, component.CaptureSerializedState());

        Assert.True(runtime.context.history.Redo().succeeded);
        IEditorSceneWorkspace workspace = runtime.context.modules.Get<SceneReloadProbe>().workspace!;
        string file = workspace.Save(scene, string.Empty);
        Assert.False(retiring.HasExited);
        Assert.False(session.retirement.IsCompleted);
        Assert.Equal(2, session.workerCount);
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))
        );
        Assert.Equal(SceneEditStatus.Applied, (await runtime.context.modules.Get<SceneEdits>().CloseSceneAsync(snapshot)).status);
        SceneAsset source = m_fixture.assets.Load<SceneAsset>(AssetPath.Project(file));
        var openRequest = new EditorActionRequest("editor/open", [EditorObjectReference.Capture(source)]);
        EditorActionResult opened = actions.Execute(openRequest);
        Assert.True(opened.succeeded, opened.message);
        GameScene reopened = Assert.IsType<GameScene>(workspace.activeScene);
        Assert.Equal(EditorObjectReference.Capture(reopened), Assert.Single(opened.objects));
        GameObject restoredOwner = reopened.GetObjects().Single(item => item.GetComponents().OfType<MissingGameBehavior>().Any());
        MissingGameBehavior reloaded = Assert.Single(restoredOwner.GetComponents().OfType<MissingGameBehavior>());
        Assert.Equal(target.persistentID, reloaded.identity.persistentID);
        Assert.Equal(edited, reloaded.CaptureSerializedState());
        EditorObjectReference reopenedTarget = EditorObjectReference.Capture(reloaded);
        Assert.Equal(ReferenceToken(restoredOwner), ReferenceValue(reopenedTarget));
        Assert.Equal(
            JsonSerializer.Serialize(asset),
            queries.GetProperties(reopenedTarget).Single(row => row.inspection.name == "note").json
        );
        Assert.Equal("41", queries.GetProperties(reopenedTarget).Single(row => row.inspection.name == "retained").json);
        PumpEditorUntil(m_fixture, runtime, () => session.retirement.IsCompleted, () => "Retiring worker", timeoutMilliseconds: 15_000);
        Assert.True(session.retirement.IsCompletedSuccessfully);
        Assert.True(retiring.HasExited);
        Assert.Equal(1, session.workerCount);
        RetireAuthoring(runtime);

        bool HasMissingDiagnostic()
            => m_fixture.host.diagnostics.Capture()
                .SelectMany(report => report.diagnostics)
                .Any(item => item.code == "INNOHR0002" && item.objectID == target.persistentID);

        string ReferenceToken(GameObject value)
        {
            RuntimeIdentity identity = value.identity.runtimeIdentity!.Value;
            return JsonSerializer.Serialize($"scene/{identity.domainID.value}/{identity.runtimeID}/{value.identity.persistentID:D}");
        }

        async Task CheckConditionsAsync(bool expanded)
        {
            Task<IReadOnlyList<ScenePropertySnapshot>> read = queries.ReadPropertiesAsync(target);
            PumpEditorUntil(m_fixture, runtime, () => read.IsCompleted, () => "Evaluating field visibility");
            IReadOnlyList<ScenePropertySnapshot> fields = await read;
            ScenePropertySnapshot detail = fields.Single(field => field.inspection.name == "detail");
            ScenePropertySnapshot summary = fields.Single(field => field.inspection.name == "summary");
            Assert.Equal(expanded, detail.inspection.isVisible);
            Assert.True(detail.canWrite);
            Assert.Equal(!expanded, summary.inspection.isVisible);
            Assert.True(summary.canWrite);
        }

        string? ReferenceValue(EditorObjectReference reference)
            => queries.GetProperties(reference).Single(row => row.inspection.name == "reference").json;

        void Assign(
            string name,
            string json,
            EditorEditGesture? gesture = null
        ) {
            ScenePropertySnapshot field = queries.GetProperties(target).Single(row => row.inspection.name == name);
            var assignment = new ScenePropertyAssignment
            {
                property = field.inspection.name,
                valueContract = field.contracts[0].contract,
                json = json
            };
            EditorActionRequest edit = actions.CreateRequest(SceneActionIDs.SET_PROPERTY, assignment, [target]);
            EditorActionResult applied = gesture is null ? actions.Execute(edit) : gesture.Execute(edit);
            Assert.True(applied.succeeded, applied.message);
        }

        AuthoringElement Inspect() => session.PrepareElementAsync(session.manifest!.revision, element).GetAwaiter().GetResult();

        void Compile()
        {
            m_fixture.Rescan();
            IScriptCompilationTicket ticket = scripting!.RequestCompilation();
            PumpEditorUntil(m_fixture, runtime, () => ticket.isCompleted, () => ticket.status, timeoutMilliseconds: 60_000);
            Assert.True(ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
        }

        void WriteBehavior(string extra)
            => m_fixture.Write("ReloadableBehavior.cs", $$"""
                using InnoEditor.Annotations;
                using InnoEngine.Assets;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                using InnoEngine.Serialization;

                [StableTypeID("d32d1688-5a05-4964-957f-28e816109234")]
                public sealed class ReloadableBehavior : GameBehavior
                {
                    [SerializableProperty]
                    public int retained { get; set; } = 7;

                    [SerializableProperty, ShowIf(nameof(retained), 23)]
                    public int detail { get; set; }

                    [SerializableProperty, HideIf(nameof(expanded))]
                    public int summary { get; set; }

                    private bool expanded => retained > 10;

                    [SerializableProperty]
                    public GameObject? reference { get; set; }

                    [SerializableProperty]
                    public TextAsset? note { get; set; }

                    {{extra}}
                }
                """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Acceptance", "Lifecycle")]
    public void BrokenPluginReplacementKeepsActiveCodeAndRemovalRetiresDependents(bool updateInPlace)
    {
        using var fixture = new ScriptingFixture(WriteUnavailableGenerationPlugin);
        fixture.Write("DependentBehavior.cs", """
            using InnoEngine.Reflection;
            using InnoEngine.Scene;
            using InnoEngine.Serialization;
            using UnavailabilityPlugin;

            [StableTypeID("69e8df54-51f2-40fd-9b47-c4ebdf18052e")]
            public sealed class DependentBehavior : GameBehavior
            {
                [SerializableProperty]
                public int retained { get; set; } = 11;

                public PluginBehavior? plugin { get; set; }
            }
            """);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult initial = fixture.CompilePending(reload);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.True(reload.ApplyPendingReload());
        RuntimeSession session = fixture.CreateEditorSession();
        using IDisposable executionScope = session.EnterExecutionScope();
        var sceneReload = new SceneReloadService(session.scenes, fixture.host.serialization, fixture.assets);
        using IDisposable registration = reloads.Register(new TestSceneReloadParticipant(sceneReload));
        GameScene scene = session.scenes.LoadNewScene("Plugin Availability");
        AvailabilitySceneState state = CreateAvailabilitySceneState(reload.authoring, fixture.host.serialization, scene);
        string installedPlugin = Path.Combine(fixture.projectRoot, "Plugins", "unavailability.iplugin");
        string detachedPlugin = Path.Combine(fixture.projectRoot, "UnavailabilityPlugin.detached");
        if (updateInPlace)
        {
            WriteUnavailableGenerationPlugin(
                fixture.projectRoot,
                fixture.host.serialization,
                "this Plugin update is deliberately invalid C#"
            );
        }
        else
        {
            File.Move(installedPlugin, detachedPlugin);
        }

        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult unavailable = fixture.CompilePendingPluginReload(reload);
        Assert.False(unavailable.success);
        Assert.Contains(unavailable.diagnostics, static diagnostic => diagnostic.severity == DiagnosticSeverity.Error);
        if (updateInPlace)
        {
            Assert.False(reload.ApplyPendingReload());
            Assert.DoesNotContain(fixture.host.modules.modules, static module => module.domain == AssemblyDomain.InnoPlugin);
            Assert.Contains(reload.authoring.manifest!.types, type => type.name == "UnavailabilityPlugin.PluginBehavior");
            AssertRecoveredAvailability(reload.authoring, state);
            Assert.Equal(GenerationState.Ready, fixture.host.modules.generations.state);
            return;
        }
        Assert.True(reload.ApplyPendingReload());
        Assert.DoesNotContain(
            fixture.host.modules.modules,
            static module => module.domain is AssemblyDomain.InnoPlugin or AssemblyDomain.InnoScripting
        );
        Assert.Empty(fixture.activePlugins);
        MissingGameBehavior missingPlugin = Assert.IsType<MissingGameBehavior>(
            state.pluginOwner.GetComponents().Single(component => component is not Transform)
        );
        MissingGameBehavior missingScript = Assert.IsType<MissingGameBehavior>(
            state.scriptOwner.GetComponents().Single(component => component is not Transform)
        );
        Assert.Equal(state.pluginComponentID, missingPlugin.identity.persistentID);
        Assert.Equal(state.scriptComponentID, missingScript.identity.persistentID);
        Assert.Equal("UnavailabilityPlugin.PluginBehavior", missingPlugin.missingTypeName);
        Assert.Equal("DependentBehavior", missingScript.missingTypeName);
        CompleteUnloadVerification(reload);
        File.Move(detachedPlugin, installedPlugin);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult recoveredCompilation = fixture.CompilePendingPluginReload(reload);
        Assert.True(recoveredCompilation.success, FormatDiagnostics(recoveredCompilation));
        Assert.True(reload.ApplyPendingReload());
        AssertRecoveredAvailability(reload.authoring, state);
        CompleteUnloadVerification(reload);
        Assert.Equal(GenerationState.Ready, fixture.host.modules.generations.state);
    }

    [Fact]
    public void NeutralSettingsCacheDoesNotPinRetiredScriptTypesWithoutAnExplicitRebuild()
    {
        using var fixture = new ScriptingFixture();
        WriteSetting(17);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult initial = fixture.CompilePending(reload);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.True(reload.ApplyPendingReload());
        using var detachedSettings = new ProjectSettingsStore(
            new FileByteDocumentStore(Path.GetFullPath(Path.Combine(fixture.projectRoot, "DetachedSettings.inno"))),
            fixture.host.types,
            fixture.host.serialization,
            new ProjectID("tests.detached.settings"),
            m_assetSerializationContext.Create(fixture.assets)
        );
        using Process previous = Process.GetProcessById(reload.authoring.processID!.Value);
        AuthoringType cached = ReadSetting();
        Assert.Equal("17", ReadValue(cached));
        WriteSetting(21);
        ScriptCompilationResult replacement = fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        AuthoringType replacementSetting = ReadSetting();
        Assert.Equal(cached.id, replacementSetting.id);
        Assert.Equal("21", ReadValue(replacementSetting));
        Assert.Equal("17", ReadValue(cached));
        Assert.DoesNotContain(fixture.host.types.current.types, type => type.stableID == cached.id);
        Assert.False(detachedSettings.TryClone(new ProjectSettingID("tests.detached.setting"), out _));
        GC.KeepAlive(detachedSettings);

        AuthoringType ReadSetting() => reload.authoring.manifest!.types.Single(type => type.settingID == "tests.detached.setting");

        string ReadValue(AuthoringType fact)
        {
            var element = new AuthoringElement(fact.id, fact.defaults, new Dictionary<string, string>());
            long revision = reload.authoring.manifest!.revision;
            return reload.authoring.PrepareElementAsync(revision, element).GetAwaiter().GetResult().values["value"];
        }

        void WriteSetting(int value)
            => fixture.Write("DetachedSetting.cs", $$"""
                using InnoEngine.Reflection;
                using InnoEngine.Serialization;
                using InnoEngine.Settings;
                [StableTypeID("109af64a-a07e-4f84-8b86-7b06a0bce526")]
                [ProjectSettingDefinition("tests.detached.setting")]
                public sealed class DetachedSetting : ISerializable
                {
                    [SerializableProperty] public int value { get; set; } = {{value}};
                }
                """);
    }

    [Fact]
    public void AuthoringRuntimeSessionDoesNotPinRetiredPluginAndScriptContexts()
    {
        using var fixture = new ScriptingFixture(WriteUnavailableGenerationPlugin);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult initial = fixture.CompilePending(reload);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.True(reload.ApplyPendingReload());
        _ = fixture.CreateEditorSession();
        ScriptCompilationResult replacement = fixture.CompilePendingPluginReload(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
    }

    [Fact]
    public void PluginRemovalUnloadsTheCommittedMissingGenerationWithoutASecondReload()
    {
        using var fixture = new ScriptingFixture(WriteUnavailableGenerationPlugin);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult initial = fixture.CompilePending(reload);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.True(reload.ApplyPendingReload());
        RuntimeSession session = fixture.CreateEditorSession();
        using IDisposable executionScope = session.EnterExecutionScope();
        var sceneReload = new SceneReloadService(session.scenes, fixture.host.serialization, fixture.assets);
        using IDisposable registration = reloads.Register(new TestSceneReloadParticipant(sceneReload));
        using Process worker = Process.GetProcessById(reload.authoring.processID!.Value);
        MissingGenerationExpectation expectation = CommitPluginRemoval(fixture, reload, session);
        CompleteUnloadVerification(reload);
        Assert.True(worker.HasExited);
        Assert.DoesNotContain(reload.authoring.manifest!.types, type => type.id == expectation.typeID);
        Assert.DoesNotContain(fixture.host.types.current.types, type => type.stableID == expectation.typeID);
        Assert.DoesNotContain(fixture.host.modules.modules, static module => module.domain == AssemblyDomain.InnoPlugin);
        MissingGameBehavior missing = Assert.IsType<MissingGameBehavior>(
            expectation.owner.GetComponents().Single(component => component is not Transform)
        );
        Assert.Equal(expectation.componentID, missing.identity.persistentID);
        Assert.Equal("UnavailabilityPlugin.PluginBehavior", missing.missingTypeName);
    }

    [Fact]
    public async Task ShutdownReleasesScriptHistoryHandlersWhileHistoryIsStillReferenced()
    {
        const string HISTORY_KIND = "tests/shutdown-history";
        m_fixture.Write("Editor/ShutdownHistoryHandler.editor.cs", $$"""
            using InnoEditor.Authoring;

            public sealed class ShutdownHistoryHandler : IAuthoringHistory
            {
                public string kind => "{{HISTORY_KIND}}";

                public string Transition(AuthoringTransition transition)
                    => transition.payload is [1] ? string.Empty : "Unknown change";
            }
            """);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.Start();
        ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        Assert.True(reload.ApplyPendingReload());

        IEditorHistory history = runtime.context.history;
        var change = new EditorHistoryChange(HISTORY_KIND, EditorHistoryPayload.FromBytes([1]));
        history.RecordApplied("Test history entry", change);
        EditorActionResult undo = runtime.interactions.Execute(new EditorActionRequest("editor/undo"));
        if (undo.completion is { } completion)
        {
            Assert.True(
                SpinWait.SpinUntil(() =>
                {
                    runtime.Flush();
                    return completion.IsCompleted;
                }, 15_000)
            );
            undo = await completion;
        }
        Assert.True(undo.succeeded, undo.message);
        Assert.True(history.canRedo);

        runtime.Dispose();
        reload.Dispose();
        m_fixture.host.modules.generations.Wait();
        GC.KeepAlive(history);
    }

    [Fact]
    public void ShutdownWaitsForPreviousRetirementBeforeUnloadingActiveScripts()
    {
        using var fixture = new ScriptingFixture(WriteUnavailableGenerationPlugin);
        using ScriptReloadHost reload = fixture.CreateReloadHost(new EditorReloadCoordinator());
        reload.Start();
        Assert.True(fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(fixture.CompilePendingPluginReload(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.Equal(GenerationState.Ready, fixture.host.modules.generations.state);
        using Process current = Process.GetProcessById(reload.authoring.processID!.Value);
        reload.Dispose();
        CompleteUnloadVerification(reload);
        Assert.True(current.HasExited);
        Assert.Equal(GenerationState.Ready, fixture.host.modules.generations.state);
        Assert.Empty(fixture.host.modules.modules);
    }

    [Fact]
    public void ShutdownPreservesLoadedScriptAssetAsMissingUntilItsTypeReturns()
    {
        using var fixture = new ScriptingFixture();
        fixture.Write("ShutdownAsset.cs", """
            using InnoEngine.Assets;
            using InnoEngine.Reflection;

            [StableTypeID("527df6c8-1373-48c9-9230-805a85590544")]
            public sealed class ShutdownAsset : AssetObject
            {
            }
            """);
        fixture.Write("ShutdownAssetImporter.editor.cs", """
            using System;
            using System.Collections.Generic;
            using InnoEditor.Assets;
            using InnoEditor.Authoring;

            public sealed class ShutdownAssetImporter : IAuthoringAssetImporter
            {
                public AuthoringImporter importer => new(
                    "tests.shutdown-script-asset",
                    [".shutdownasset"],
                    Guid.Parse("527df6c8-1373-48c9-9230-805a85590544")
                );

                public AuthoringAssetProduct Import(AuthoringSource source)
                    => new(new ShutdownAsset(), new Dictionary<string, byte[]> { ["runtime"] = source.content });
            }
            """);
        fixture.Write("Content/value.shutdownasset", "last-good");
        (Guid persistentID, Guid stableTypeID) = LoadScriptAssetAndUnloadScripts(fixture);
        Assert.Empty(fixture.host.modules.modules);
        Assert.True(fixture.assets.TryGetInfo(persistentID, out AssetInfo? preserved));
        Assert.Equal(AssetImportStatus.Imported, preserved!.status);
        Assert.Equal(stableTypeID, preserved.stableAssetTypeID);
        AssetObject missing = ((IAssetReferenceResolver)fixture.assets).Resolve(
            persistentID,
            stableTypeID,
            "Content/value.shutdownasset",
            typeof(AssetObject),
            "$test"
        );
        Assert.True(missing.isMissing);
        Assert.Equal(persistentID, missing.identity.persistentID);

        using ScriptReloadHost restored = fixture.CreateReloadHost();
        restored.Start();
        ScriptCompilationResult result = fixture.CompilePending(restored);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(restored.ApplyPendingReload());
        AssetObject loaded = fixture.assets.Load(AssetPath.Project("Content/value.shutdownasset"), typeof(AssetObject));
        Assert.False(loaded.isMissing);
        Assert.Equal(persistentID, loaded.identity.persistentID);
        Assert.True(fixture.assets.TryGetInfo(persistentID, out AssetInfo? current));
        Assert.Equal(stableTypeID, current!.stableAssetTypeID);
    }

    private void VerifyCliEdit(
        EditorInteractionRuntime runtime,
        EditorObjectReference target,
        MissingGameBehavior component,
        byte[] edited
    ) {
        string discovery = Path.Combine(m_fixture.projectRoot, "Discovery");
        var options = new EditorAutomationServerOptions
        {
            projectDirectory = m_fixture.projectRoot,
            discoveryDirectory = discovery
        };
        var server = new EditorAutomationServer(options, runtime.interactions);
        try
        {
            EditorAutomationTarget[] targets = [EditorAutomationTarget.Capture(target, server.session.sessionID)];
            JsonElement fields = Send(new { operation = "query", query = "scene/properties", targets });
            JsonElement retained = fields.GetProperty("data").EnumerateArray().Single(item => (
                item.GetProperty("inspection").GetProperty("name").GetString() == "retained"
            ));
            var arguments = new ScenePropertyAssignment
            {
                property = "retained",
                valueContract = retained.GetProperty("contracts")[0].GetProperty("contract").GetString()!,
                expectedJson = retained.GetProperty("json").GetString(),
                json = "52"
            };
            Send(new { operation = "execute", action = SceneActionIDs.SET_PROPERTY, targets, arguments });
            SceneQueries queries = runtime.context.modules.Get<SceneQueries>();
            Assert.Equal("52", queries.GetProperties(target).Single(row => row.inspection.name == "retained").json);
            Send(new { operation = "execute", action = "editor/undo" });
            Assert.Equal(edited, component.CaptureSerializedState());
        }
        finally
        {
            Stopwatch retirement = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    server.Dispose();
                    break;
                }
                catch (RetirementPendingException) when (retirement.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(1);
                }
            }
        }

        JsonElement Send(object request)
        {
            using var input = new StringReader(JsonSerializer.Serialize(request) + Environment.NewLine);
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<int> cli = new EditorCliApplication().RunAsync(
                ["attach", "--session", server.session.sessionID.ToString("D"), "--discovery", discovery, "--stdio"],
                input,
                output,
                error,
                timeout.Token
            );
            PumpEditorUntil(m_fixture, runtime, Pump, error.ToString);
            Assert.True(cli.GetAwaiter().GetResult() == 0, error.ToString() + output);
            JsonElement response = JsonSerializer.Deserialize<JsonElement>(output.ToString());
            Assert.True(response.GetProperty("status").GetString() == "Succeeded", output.ToString());
            return response;

            bool Pump()
            {
                _ = server.Pump();
                return cli.IsCompleted;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private string? ReadLanguageDisplayName(
        IEditorInteractionHost interactions,
        string languageID
    ) {
        _ = m_editorTextLanguages.Find(interactions, languageID, out string? displayName);
        return displayName;
    }

    private static void RetireAuthoring(EditorInteractionRuntime runtime)
    {
        ScriptAuthoringSession session = runtime.context.modules.Get<IEditorAuthoring>().authoring;
        runtime.Dispose();
        session.retirement.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    private static string TextProvider(string symbol) => $$"""
        using InnoEditor.Authoring;

        public sealed class TextProvider : IAuthoringLanguage
        {
            public AuthoringLanguage language => new("tests.cache", "{{symbol}}");

            public AuthoringAnalysis Analyze(AuthoringText document)
                => new([new("{{symbol}}", string.Empty)], [], [], [], null);
        }
        """;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertRecoveredAvailability(
        ScriptAuthoringSession session,
        AvailabilitySceneState state
    ) {
        Check(state.pluginOwner, state.pluginComponentID, "47");
        Check(state.scriptOwner, state.scriptComponentID, "73");

        void Check(
            GameObject owner,
            Guid persistentID,
            string expected
        ) {
            MissingGameBehavior component = Assert.Single(owner.GetComponents().OfType<MissingGameBehavior>());
            Assert.Equal(persistentID, component.identity.persistentID);
            var element = new AuthoringElement(
                component.missingType.stableID,
                component.CaptureSerializedState(),
                new Dictionary<string, string>()
            );
            AuthoringElement read = session.PrepareElementAsync(session.manifest!.revision, element).GetAwaiter().GetResult();
            Assert.Equal(expected, read.values["retained"]);
            Assert.Equal(element.properties, read.properties);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Guid persistentID, Guid stableTypeID) LoadScriptAssetAndUnloadScripts(ScriptingFixture fixture)
    {
        using ScriptReloadHost reload = fixture.CreateReloadHost(new EditorReloadCoordinator());
        reload.Start();
        ScriptCompilationResult compilation = fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        Assert.True(reload.ApplyPendingReload());
        AuthoringType type = reload.authoring.manifest!.types.Single(item => item.name == "ShutdownAsset");
        Assert.DoesNotContain(fixture.host.types.current.types, item => item.stableID == type.id);
        AssetObject loaded = fixture.assets.Load(AssetPath.Project("Content/value.shutdownasset"), typeof(AssetObject));
        Assert.False(loaded.isMissing);
        Assert.True(fixture.assets.TryGetInfo(loaded.identity.persistentID, out AssetInfo? imported));
        Assert.Equal(AssetImportStatus.Imported, imported!.status);
        Guid persistentID = loaded.identity.persistentID;
        Guid stableTypeID = imported.stableAssetTypeID;
        Assert.Equal(type.id, stableTypeID);
        reload.Dispose();
        return (persistentID, stableTypeID);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AvailabilitySceneState CreateAvailabilitySceneState(
        ScriptAuthoringSession session,
        SerializationRegistry serialization,
        GameScene scene
    ) {
        GameObject pluginOwner = scene.CreateObject("Plugin Owner");
        GameObject scriptOwner = scene.CreateObject("Script Owner");
        Guid plugin = Attach(pluginOwner, "UnavailabilityPlugin.PluginBehavior", 47);
        Guid script = Attach(scriptOwner, "DependentBehavior", 73);
        return new AvailabilitySceneState(pluginOwner, scriptOwner, plugin, script);

        Guid Attach(
            GameObject owner,
            string name,
            int value
        ) {
            AuthoringType declaration = session.manifest!.types.Single(type => type.name == name);
            byte[] state = serialization.EncodeDetachedProperty("retained", typeof(int), value);
            return scene.AttachSerializedComponent(owner, new TypeRef(declaration.id), name, state).identity.persistentID;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MissingGenerationExpectation CommitPluginRemoval(
        ScriptingFixture fixture,
        ScriptReloadHost reload,
        RuntimeSession session
    ) {
        GameScene scene = session.scenes.LoadNewScene("Plugin Removal");
        GameObject owner = scene.CreateObject("Plugin Owner");
        AuthoringType plugin = reload.authoring.manifest!.types.Single(type => type.name == "UnavailabilityPlugin.PluginBehavior");
        GameBehavior component = scene.AttachSerializedComponent(owner, new TypeRef(plugin.id), plugin.name, plugin.defaults);
        Guid componentID = component.identity.persistentID;
        string installedPlugin = Path.Combine(fixture.projectRoot, "Plugins", "unavailability.iplugin");
        string detachedPlugin = Path.Combine(fixture.projectRoot, "UnavailabilityPlugin.detached");
        File.Move(installedPlugin, detachedPlugin);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult unavailable = fixture.CompilePendingPluginReload(reload);
        Assert.True(unavailable.success, FormatDiagnostics(unavailable));
        Assert.DoesNotContain(unavailable.moduleDeployments, static request => request.domain == AssemblyDomain.InnoPlugin);
        Assert.DoesNotContain(
            unavailable.moduleDeployments.SelectMany(static request => request.upstreamModuleNames),
            static moduleName => string.Equals(moduleName, "Plugin.tests.unavailability", StringComparison.Ordinal)
        );
        Assert.True(reload.ApplyPendingReload());
        Assert.DoesNotContain(
            fixture.host.modules.modules,
            static module => (
                module.domain == AssemblyDomain.InnoPlugin
                || module.upstreamModuleNames.Contains("Plugin.tests.unavailability", StringComparer.Ordinal)
            )
        );
        return new MissingGenerationExpectation(owner, componentID, plugin.id);
    }

    private static void WriteUnavailableGenerationPlugin(
        string projectRoot,
        SerializationRegistry serialization
    ) => WriteUnavailableGenerationPlugin(projectRoot, serialization, """
            using InnoEngine.Reflection;
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            namespace UnavailabilityPlugin;

            [StableTypeID("a7b5f773-184f-4bd1-bf93-e4b1088d9d68")]
            public sealed class PluginBehavior : GameBehavior
            {
                [SerializableProperty]
                public int retained { get; set; } = 5;
            }
            """);

    private static void WriteUnavailableGenerationPlugin(
        string projectRoot,
        SerializationRegistry serialization,
        string source
    ) => WritePluginPackage(
        projectRoot,
        "unavailability.iplugin",
        serialization,
        new PluginManifest { pluginId = "tests.unavailability", displayName = "Unavailability Test Plugin" },
        new Dictionary<string, byte[]>
        {
            ["Assets/PluginBehavior.cs"] = Encoding.UTF8.GetBytes(source),
            ["Assets/PluginBehavior.cs.imeta"] = CreateScriptSourceMeta(
                serialization,
                Guid.Parse("37f9751f-a7de-43c7-94ac-c8e854762d49")
            )
        }
    );

    private readonly record struct MissingGenerationExpectation(
        GameObject owner,
        Guid componentID,
        Guid typeID
    );

    private readonly record struct AvailabilitySceneState(
        GameObject pluginOwner,
        GameObject scriptOwner,
        Guid pluginComponentID,
        Guid scriptComponentID
    );

    private sealed class TestSceneReloadParticipant(SceneReloadService reload) : IEditorReloadParticipant
    {
        public IGenerationChange Capture(AssemblyReloadContext context)
            => new TestSceneReloadTransaction(reload.Capture(context.GetContext<TypeCacheReloadContext>()));

        public void RefreshDiagnostics() {}
    }

    private sealed class TestSceneReloadTransaction(ISceneReloadStateTransfer transfer) : IGenerationChange
    {
        public void PrepareForActivation() => transfer.PrepareForActivation();

        public void Apply() => transfer.Apply();

        public void Complete() => transfer.Complete();

        public void RollbackStructure() => transfer.RollbackStructure();

        public void RestorePreviousState() => transfer.RestorePreviousState();
    }
}
