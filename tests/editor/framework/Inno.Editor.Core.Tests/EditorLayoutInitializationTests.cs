using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.IO;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed class EditorLayoutInitializationTests : IDisposable
{
    private const string TEMPLATE = """
                                      [AvaloniaWorkbench]
                                      BottomWeight=0.25

                                      [InnoEditor][Panels]
                                      scene.hierarchy=true
                                      inspector.selection=true
                                      rendering.scene-view=true
                                      rendering.game-view=true
                                      asset.file-browser=true
                                      logging.console=true
                                      runtime.stats=true
                                      rendering.shader-editor=true
                                      """ + "\n";

    private readonly PathBoundary m_paths = new();

    private readonly string m_owner = Path.Combine(Path.GetTempPath(), "InnoInitialLayoutTests");
    private readonly string m_root;

    public EditorLayoutInitializationTests()
    {
        m_root = m_paths.Resolve(m_owner, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(m_root);
    }

    [Fact]
    public void MissingProjectDocumentReceivesOnlyTheStandardLayout()
    {
        string template = TEMPLATE;
        EditorContext context = CreateContext(template);
        Assert.Equal(template, File.ReadAllText(context.layoutPath));
        Assert.False(context.SaveLayoutIfChanged());
        Assert.Equal(["Panels"], context.GetLayoutSectionNames());
        Assert.True(context.TryGetLayoutSection("Panels", out IReadOnlyDictionary<string, string> panels));
        Assert.Equal(8, panels.Count);
        Assert.All(panels.Values, value => Assert.Equal("true", value));
        Assert.DoesNotContain("Module.", template, StringComparison.Ordinal);
        Assert.DoesNotContain("FlappyBird", template, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sprite Animation", template, StringComparison.Ordinal);
        Assert.DoesNotContain("Compiling Scripts", template, StringComparison.Ordinal);
        Assert.DoesNotContain("Export as", template, StringComparison.Ordinal);
        Assert.DoesNotContain("Debug##", template, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[AvaloniaWorkbench]\nBottomWeight=0.3\n\n[InnoEditor][Panels]\nscene.hierarchy=false\n")]
    public void ExistingDocumentIsAuthoritativeIncludingAnIntentionallyEmptyFile(string document)
    {
        string path = Path.Combine(m_root, "editor.ini");
        File.WriteAllText(path, document);
        var timestamp = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, timestamp);
        byte[] bytes = File.ReadAllBytes(path);
        EditorContext context = CreateContext(TEMPLATE);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        Assert.False(context.SaveLayoutIfChanged());
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void ConcurrentInitializersNeverReplaceTheWinningDocument()
    {
        var layouts = new ConcurrentBag<string>();
        Parallel.For(0, 16, index =>
        {
            string document = $"[AvaloniaWorkbench]\nLeftWeight={index}\n";
            layouts.Add(CreateContext(document).presentationLayout);
        });
        string winner = CreateContext(null).presentationLayout;
        Assert.All(layouts, value => Assert.Equal(winner, value));
        Assert.Single(Directory.GetFiles(m_root));
    }

    [Fact]
    public void FailedCreationDoesNotLeaveAPartialFileOrStagingPayload()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "editor.ini"));
        Assert.Throws<IOException>(() => CreateContext(TEMPLATE));
        Assert.Empty(Directory.GetFiles(m_root));
    }

    [Fact]
    public void OrdinarySaveAndReopenRetainLayoutAndIndependentStateSections()
    {
        EditorContext context = CreateContext(TEMPLATE);
        context.SetLayoutSection("Module.fixture", new Dictionary<string, string> { ["value"] = "42" });
        context.SetPresentationLayout("[AvaloniaWorkbench]\nBottomWeight=0.4\n");
        context.SaveLayout();
        byte[] saved = File.ReadAllBytes(context.layoutPath);
        EditorContext reopened = CreateContext(TEMPLATE);
        Assert.Contains("BottomWeight=0.4", reopened.presentationLayout);
        Assert.True(reopened.TryGetLayoutSection("Module.fixture", out IReadOnlyDictionary<string, string> values));
        Assert.Equal("42", values["value"]);
        Assert.True(reopened.TryGetLayoutSection("Panels", out IReadOnlyDictionary<string, string> panels));
        Assert.Equal(8, panels.Count);
        Assert.Equal(saved, File.ReadAllBytes(reopened.layoutPath));
        Assert.Single(Directory.GetFiles(m_root));
    }

    [Fact]
    public void AContextWithoutACompositionDefaultRemainsPassive()
    {
        EditorContext context = CreateContext(null);
        Assert.False(File.Exists(context.layoutPath));
        Assert.Empty(context.presentationLayout);
        Assert.Empty(context.GetLayoutSectionNames());
    }

    public void Dispose() => Directory.Delete(m_paths.RequireUnlinkedPath(m_owner, m_root), recursive: true);

    private EditorContext CreateContext(string? initialDocument)
        => new(m_root, new EditorKeyboardPolicy(KeyModifier.Control, "Ctrl"), initialDocument);
}
