using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Icons;
using Inno.Editor.Interactions;
using Inno.Plugins;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptFontIconTests : ScriptingPipelineFixture
{
    [Fact]
    public void InstalledTypeDeclaresItsIconAndModuleFollowsItsFontAcrossReplacementAndUnmount()
    {
        const string FONT = "QuestIcons.editor.ttf";
        const string PACKAGE = "icons.iplugin";
        const string ICON = "fixture.icons:quest";
        const string REPLACEMENT_ICON = "fixture.icons:quest-updated";
        const string PLUGIN = "fixture.icons";
        const string MODULE = "fixture.icons.quest";
        Guid assetTypeID = Guid.NewGuid();
        Guid moduleScriptID = Guid.NewGuid();
        Guid assetScriptID = Guid.NewGuid();
        string fontFixtures = Path.Combine(AppContext.BaseDirectory, "TestData");
        byte[] original = File.ReadAllBytes(Path.Combine(fontFixtures, "LatoLatin-Regular.ttf"));
        byte[] replacement = File.ReadAllBytes(Path.Combine(fontFixtures, "LatoLatin-Bold.ttf"));
        string source = Path.Combine(m_fixture.projectRoot, "Assets", FONT);
        File.WriteAllBytes(source, original);
        m_fixture.Rescan();
        Assert.True(m_fixture.assets.TryGetInfo(AssetPath.Project(FONT), out AssetInfo? info));
        Assert.NotNull(info);
        Guid fontID = info.persistentID;
        byte[] fontMetadata = File.ReadAllBytes(source + ".imeta");

        using var fixture = new ScriptingFixture((
            root,
            serialization
        ) => Install(root, serialization, original));
        fixture.Write("ProjectIcons.editor.cs", """
            using InnoEditor.Core;
            using InnoEditor.Interactions;

            [EditorModule("fixture.project.icons")]
            public sealed class ProjectIcons : EditorModule { }
            """);
        fixture.Rescan();
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult initial = fixture.CompilePending(reload);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime(
            reloads,
            previews: null,
            AssetSerializationContext.Create(fixture.assets.ForScope(AssetDeploymentScope.AuthoringOnly))
        );
        runtime.Start();
        Assert.True(runtime.interactions.TryGetModule(out EditorTypeIconCatalog? icons));
        Assert.NotNull(icons);
        Assert.Equal(ICON, icons.Get(assetTypeID));
        Assert.Empty(ReadIcons(fixture, icons));
        Assert.True(runtime.interactions.TryGetModule(out EditorModuleConfiguration? configuration));
        Assert.NotNull(configuration);
        IReadOnlyList<(string id, string name, bool isBuiltIn, string? pluginID)> declarations = runtime.interactions
            .GetModuleDeclarations();
        Assert.Contains((MODULE, "QuestIcons", false, PLUGIN), declarations);
        Assert.Contains(("fixture.project.icons", "ProjectIcons", false, null), declarations);
        Assert.Contains(("assets.module-configuration", nameof(EditorModuleConfiguration), true, null), declarations);
        Assert.Equal(ICON, ReadPanelIcon(runtime));
        Assert.DoesNotContain(configuration.Inspect(MODULE), value => value.field.name == "hidden");
        Assert.False(configuration.Inspect(MODULE).Single(value => value.field.name == "version").field.canWrite);
        var pluginFont = new AssetPath(new AssetSourceID(PLUGIN), FONT);
        (DataAssetProperty field, string? revision) field = configuration.Inspect(MODULE).Single(value => value.field.name == "font");
        (AssetPath path, string token) choice = Assert.Single(configuration.GetReferenceChoices(field.field.contracts[0].contract));
        Assert.Equal(pluginFont, choice.path);
        Assert.False(EditFont($"\"asset/{fontID:D}/{Guid.NewGuid():D}\"").succeeded);
        Assert.Equal("null", configuration.Inspect(MODULE).Single(value => value.field.name == "font").field.json);
        EditorActionResult edit = EditFont($"\"{choice.token}\"");
        Assert.True(edit.succeeded, edit.message);
        Assert.True(runtime.interactions.history.Undo().succeeded);
        Assert.Empty(ReadIcons(fixture, icons));
        Assert.True(runtime.interactions.history.Redo().succeeded);
        runtime.SaveState();
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) first = Assert.Single(ReadIcons(fixture, icons));
        Assert.Equal((ICON, fontID, "A"), (first.id, first.fontID, first.text));
        using (ArtifactLease font = fixture.assets.AcquireArtifact(fontID, EditorFontIcons.FONT_DATA_OUTPUT))
        {
            Assert.Equal(font.info.key, first.fontKey);
        }
        Assert.False(fixture.assets.ForScope(AssetDeploymentScope.Runtime).CanAccess(pluginFont));

        Install(fixture.projectRoot, fixture.host.serialization, replacement);
        ApplyPluginChange(reload);
        Assert.Equal(ICON, icons.Get(assetTypeID));
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) updated = Assert.Single(ReadIcons(fixture, icons));
        Assert.Equal((first.id, first.fontID, first.text), (updated.id, updated.fontID, updated.text));
        Assert.NotEqual(first.fontKey, updated.fontKey);
        using (ArtifactLease font = fixture.assets.AcquireArtifact(fontID, EditorFontIcons.FONT_DATA_OUTPUT))
        {
            Assert.Equal(font.info.key, updated.fontKey);
            Assert.Equal(replacement, font.ReadAllBytes());
        }

        Install(fixture.projectRoot, fixture.host.serialization, original, failStart: true, iconID: REPLACEMENT_ICON);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult rejected = fixture.CompilePendingPluginReload(reload);
        Assert.True(rejected.success, FormatDiagnostics(rejected));
        RejectPluginCandidate(fixture, reload);
        CompleteUnloadVerification(reload);
        Assert.Equal(ICON, icons.Get(assetTypeID));
        Assert.Equal(updated, Assert.Single(ReadIcons(fixture, icons)));
        Assert.Equal($"\"{choice.token}\"", configuration.Inspect(MODULE).Single(value => value.field.name == "font").field.json);

        File.Delete(Path.Combine(fixture.projectRoot, "Plugins", PACKAGE));
        ApplyPluginChange(reload);
        Assert.Null(icons.Get(assetTypeID));
        Assert.Empty(ReadIcons(fixture, icons));

        Install(fixture.projectRoot, fixture.host.serialization, original);
        ApplyPluginChange(reload);
        Assert.True(fixture.assets.TryGetInfo(fontID, out AssetInfo? reinstalledFont));
        Assert.Equal(AssetImportStatus.Imported, reinstalledFont!.status);
        DataAssetProperty restoredField = configuration.Inspect(MODULE).Single(value => value.field.name == "font").field;
        Assert.Equal($"\"{choice.token}\"", restoredField.json);
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) reinstalled = Assert.Single(ReadIcons(fixture, icons));
        Assert.Equal((first.id, first.fontID, first.text), (reinstalled.id, reinstalled.fontID, reinstalled.text));

        const string LOCAL_FONT = "Local.editor.ttf";
        const string MOVED_FONT = "Renamed.editor.ttf";
        const string TEST_FONT = "Hidden.tests.ttf";
        string projectAssets = Path.Combine(fixture.projectRoot, "Assets");
        File.WriteAllBytes(Path.Combine(projectAssets, LOCAL_FONT), original);
        File.WriteAllBytes(Path.Combine(projectAssets, TEST_FONT), original);
        fixture.Rescan();
        AssetPath localPath = AssetPath.Project(LOCAL_FONT);
        AssetPath movedPath = AssetPath.Project(MOVED_FONT);
        Assert.True(fixture.assets.TryGetInfo(AssetPath.Project(TEST_FONT), out AssetInfo? testsFont));
        Assert.NotNull(testsFont);
        Assert.False(EditFont($"\"asset/{testsFont.persistentID:D}/{testsFont.stableAssetTypeID:D}\"").succeeded);
        (AssetPath path, string token) local = configuration
            .GetReferenceChoices(field.field.contracts[0].contract)
            .Single(value => value.path == localPath);
        EditorActionResult assignLocal = EditFont($"\"{local.token}\"");
        Assert.True(assignLocal.succeeded, assignLocal.message);
        Guid localFontID = Assert.Single(ReadIcons(fixture, icons)).fontID;

        fixture.assets.Move(localPath, movedPath);
        runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal($"\"{local.token}\"", configuration.Inspect(MODULE).Single(value => value.field.name == "font").field.json);
        Assert.Equal(localFontID, Assert.Single(ReadIcons(fixture, icons)).fontID);

        string movedFile = Path.Combine(projectAssets, MOVED_FONT);
        string movedMetadata = movedFile + ".imeta";
        byte[] movedIdentity = File.ReadAllBytes(movedMetadata);
        File.Delete(movedFile);
        fixture.Rescan();
        runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(
            $"\"missing/{localFontID:D}\"",
            configuration.Inspect(MODULE).Single(value => value.field.name == "font").field.json
        );
        Assert.Empty(ReadIcons(fixture, icons));
        runtime.SaveState();
        File.WriteAllBytes(movedFile, original);
        File.WriteAllBytes(movedMetadata, movedIdentity);
        fixture.Rescan();
        Assert.True(fixture.assets.TryGetInfo(movedPath, out AssetInfo? restoredFont));
        Assert.NotNull(restoredFont);
        Assert.Equal(localFontID, restoredFont.persistentID);
        runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(localFontID, Assert.Single(ReadIcons(fixture, icons)).fontID);

        EditorActionResult clear = EditFont("null");
        Assert.True(clear.succeeded, clear.message);
        Assert.Empty(ReadIcons(fixture, icons));
        runtime.SaveState();
        Install(fixture.projectRoot, fixture.host.serialization, replacement, iconID: REPLACEMENT_ICON);
        ApplyPluginChange(reload);
        Assert.Equal(REPLACEMENT_ICON, icons.Get(assetTypeID));
        Assert.Equal(REPLACEMENT_ICON, ReadPanelIcon(runtime));
        Assert.Empty(ReadIcons(fixture, icons));
        Assert.Equal("null", configuration.Inspect(MODULE).Single(value => value.field.name == "font").field.json);

        EditorActionResult EditFont(string json)
        {
            string revision = configuration.Inspect(MODULE).Single(value => value.field.name == "font").revision!;
            return runtime.interactions.Execute(
                runtime.interactions.CreateRequest(
                    EditorModulePropertyEdit.ACTION,
                    new EditorModulePropertyEdit { module = MODULE, property = "font", revision = revision, json = json }
                )
            );
        }

        void ApplyPluginChange(ScriptReloadHost reload)
        {
            Assert.True(fixture.RefreshPlugins());
            ScriptCompilationResult candidate = fixture.CompilePendingPluginReload(reload);
            Assert.True(candidate.success, FormatDiagnostics(candidate));
            Assert.True(reload.ApplyPendingReload());
            runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
            CompleteUnloadVerification(reload);
        }

        void Install(
            string root,
            SerializationRegistry serialization,
            byte[] font,
            bool failStart = false,
            string iconID = ICON
        ) => WritePluginPackage(
            root,
            PACKAGE,
            serialization,
            new PluginManifest { pluginId = PLUGIN, displayName = "Icon Font Fixture" },
            new Dictionary<string, byte[]>
            {
                [$"Assets/{FONT}"] = font,
                [$"Assets/{FONT}.imeta"] = fontMetadata,
                ["Assets/QuestAsset.cs"] = Encoding.UTF8.GetBytes($$"""
                    using InnoEngine.Assets;
                    using InnoEngine.Reflection;
                    using InnoEditor.Annotations;

                    [StableTypeID("{{assetTypeID:D}}")]
                    [Icon("{{iconID}}")]
                    public sealed class QuestAsset : AssetObject { }
                    """),
                ["Assets/QuestAsset.cs.imeta"] = CreateScriptSourceMeta(serialization, assetScriptID),
                ["Assets/QuestIcons.editor.cs"] = Encoding.UTF8.GetBytes($$"""
                    using System;
                    using InnoEngine.Serialization;
                    using InnoEngine.Text;
                    using InnoEditor.Annotations;
                    using InnoEditor.Core;
                    using InnoEditor.Interactions;
                    using InnoEditor.Icons;

                    [EditorModule("{{MODULE}}")]
                    public sealed class QuestIcons : EditorModule
                    {
                        [SerializableProperty]
                        public FontAsset? font { get; set; }

                        [SerializableProperty(PropertyVisibility.Hide)]
                        public int hidden { get; set; }

                        [SerializableProperty(PropertyVisibility.Readonly)]
                        public int version { get; set; } = 1;

                        protected override void OnStart(EditorContext context)
                        {
                            var icons = context.modules.Get<EditorTypeIconCatalog>();
                            RefreshGlyph(context);
                            if (icons.Get<QuestAsset>() != "{{iconID}}")
                            {
                                throw new InvalidOperationException("The active module could not read its icon.");
                            }
                            {{(failStart ? """throw new InvalidOperationException("Rejected after registering a glyph.");""" : string.Empty)}}
                        }

                        protected override void OnConfigurationChanged(EditorContext context) => RefreshGlyph(context);

                        private void RefreshGlyph(EditorContext context)
                        {
                            var icons = context.modules.Get<EditorTypeIconCatalog>();
                            if (font is { isMissing: false })
                            {
                                icons.RegisterGlyph("{{iconID}}", font, "A");
                            }
                            else
                            {
                                icons.UnregisterGlyph("{{iconID}}");
                            }
                        }
                    }

                    [EditorPanel("fixture.icons.panel", "Quest Icons", defaultOpen: false)]
                    [Icon("{{iconID}}")]
                    public sealed class QuestIconsPanel : EditorContentPanel
                    {
                        protected override void BuildContent(EditorPanelContent content, EditorContext context) { }
                    }
                    """),
                ["Assets/QuestIcons.editor.cs.imeta"] = CreateScriptSourceMeta(serialization, moduleScriptID)
            }
        );
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ReadPanelIcon(EditorInteractionRuntime runtime)
        => Assert.Single(runtime.panels, panel => panel.id == "fixture.icons.panel").iconID;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RejectPluginCandidate(
        ScriptingFixture fixture,
        ScriptReloadHost reload
    ) {
        Exception? failure = Record.Exception(() => reload.ApplyPendingReload());
        Assert.NotNull(failure);
        Assert.Contains("Rejected after registering a glyph.", failure.ToString());
        fixture.RejectPluginCandidate();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IReadOnlyList<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> ReadIcons(
        ScriptingFixture fixture,
        EditorTypeIconCatalog icons
    ) => EditorFontIcons.Read(icons, fixture.assets, fixture.host.types.current);
}
