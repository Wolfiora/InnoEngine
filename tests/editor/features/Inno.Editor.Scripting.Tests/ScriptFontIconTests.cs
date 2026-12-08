using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Icons;
using Inno.Editor.Interactions;
using Inno.Plugins;
using Inno.Text.Assets;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptFontIconTests : ScriptingPipelineFixture
{
    [Fact]
    public void NamedGlyphsFollowTheirFontAcrossReimportAndPluginUnmount()
    {
        const string C_FILE = "QuestIcons.editor.ttf";
        const string C_ICON = "fixture.icons:quest";
        string source = Path.Combine(m_fixture.projectRoot, "Assets", C_FILE);
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "LatoLatin-Regular.ttf"));
        File.WriteAllBytes(source, font);
        m_fixture.Rescan();
        AssetPath path = AssetPath.Project(C_FILE);
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        EditorInteractions interactions = runtime.interactions;
        Assert.True(interactions.TryGetModule(out AssetImportSettingsEdits? edits));
        Assert.NotNull(edits);
        Assert.True(m_fixture.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        Assert.Empty(ReadIcons(m_fixture));

        var settings = new FontImportSettings();
        settings.namedGlyphs[C_ICON] = "A";
        settings.namedGlyphs["fixture.icons:bad:id"] = "A";
        settings.namedGlyphs["inno:reserved"] = "A";
        settings.namedGlyphs["fixture.icons:empty"] = string.Empty;
        Apply();
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) first = Assert.Single(ReadIcons(m_fixture));
        Assert.Equal((C_ICON, "A"), (first.id, first.text));

        using ArtifactLease oldFont = m_fixture.assets.AcquireArtifact(first.fontID, "font-data");
        Assert.Equal(oldFont.info.key, first.fontKey);
        settings.namedGlyphs[C_ICON] = "B";
        Apply();
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) updated = Assert.Single(ReadIcons(m_fixture));
        Assert.Equal((C_ICON, first.fontID, "B"), (updated.id, updated.fontID, updated.text));
        using ArtifactLease currentFont = m_fixture.assets.AcquireArtifact(first.fontID, "font-data");
        Assert.NotEqual(first.fontKey, updated.fontKey);
        Assert.Equal(currentFont.info.key, updated.fontKey);
        Assert.Equal(oldFont.info.contentHash, currentFont.info.contentHash);
        Assert.True(interactions.history.Undo().succeeded);
        Assert.Equal(first, Assert.Single(ReadIcons(m_fixture)));
        Assert.True(interactions.history.Redo().succeeded);
        Assert.Equal(updated, Assert.Single(ReadIcons(m_fixture)));
        byte[] metadata = File.ReadAllBytes(source + ".imeta");

        using var installed = new ScriptingFixture((
            root,
            serialization
        ) => WritePluginPackage(
            root,
            "icons.iplugin",
            serialization,
            new PluginManifest { pluginId = "fixture.icons", displayName = "Icon Font Fixture" },
            new Dictionary<string, byte[]>
            {
                [$"Assets/{C_FILE}"] = font,
                [$"Assets/{C_FILE}.imeta"] = metadata
            }
        ));
        (string id, Guid fontID, AssetArtifactKey fontKey, string text) packaged = Assert.Single(ReadIcons(installed));
        Assert.Equal((C_ICON, first.fontID, "B"), (packaged.id, packaged.fontID, packaged.text));
        using (ArtifactLease packagedFont = installed.assets.AcquireArtifact(packaged.fontID, "font-data"))
        {
            Assert.Equal(packagedFont.info.key, packaged.fontKey);
        }
        var pluginFont = new AssetPath(new AssetSourceID("fixture.icons"), C_FILE);
        Assert.False(installed.assets.ForScope(AssetDeploymentScope.Runtime).CanAccess(pluginFont));
        File.WriteAllBytes(Path.Combine(installed.projectRoot, "Assets", C_FILE), font);
        installed.Rescan();
        bool addedDuplicate = installed.assets.SaveImportSettings(
            path,
            settings,
            installed.assets.GetImportSettings(path).fingerprint
        );
        Assert.True(addedDuplicate);
        Assert.Empty(ReadIcons(installed));
        settings.namedGlyphs.Clear();
        bool removedDuplicate = installed.assets.SaveImportSettings(
            path,
            settings,
            installed.assets.GetImportSettings(path).fingerprint
        );
        Assert.True(removedDuplicate);
        Assert.Equal(packaged, Assert.Single(ReadIcons(installed)));
        using AssetSourceMountTransaction unmount = installed.assets.PrepareSourceMounts(
            installed.assets.sourceMounts.Where(static mount => mount.id == AssetSourceID.project).ToArray()
        );
        unmount.Activate();
        unmount.Complete();
        Assert.Empty(ReadIcons(installed));

        void Apply()
        {
            AssetImportSettingsSnapshot snapshot = m_fixture.assets.GetImportSettings(path);
            EditorActionRequest request = interactions.CreateRequest(
                AssetActionIDs.IMPORT_SETTINGS,
                edits.CaptureRequest(settings, snapshot.fingerprint),
                [EditorObjectReference.Capture(entry)]
            );
            EditorActionResult result = interactions.Execute(request);
            Assert.True(result.succeeded, result.message);
        }
    }

    private static IReadOnlyList<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> ReadIcons(ScriptingFixture fixture)
        => EditorFontIcons.Read(
            fixture.assets,
            fixture.host.types.current,
            fixture.host.serialization,
            fixture.host.logs.CreateLogger<ScriptFontIconTests>()
        );
}
