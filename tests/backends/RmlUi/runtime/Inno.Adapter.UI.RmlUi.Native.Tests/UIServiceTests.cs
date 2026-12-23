using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.UI.RmlUi;
using Inno.Adapter.UI.RmlUi.Authoring;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Testing.Runtime;
using Inno.Text;
using Inno.UI;
using Inno.UI.Assets;
using Inno.UI.Runtime;

namespace Inno.Adapter.UI.RmlUi.Native.Tests;

public sealed class UIServiceTests : IDisposable
{
    private readonly DiagnosticHub m_diagnostics = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly string m_root;
    private readonly string m_assets;
    private readonly string m_library;
    private readonly LogRouter m_logs = new();
    private readonly ModuleHost m_modules;
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;

    public UIServiceTests()
    {
        m_root = Path.Combine(Path.GetTempPath(), "InnoUiTests", Guid.NewGuid().ToString("N"));
        m_assets = Path.Combine(m_root, "Assets");
        m_library = Path.Combine(m_root, "Library");
        Directory.CreateDirectory(m_assets);
        m_identityScope = m_identities.EnterScope();
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(UIServiceTests).Assembly)
        });
        _ = Assembly.Load("Inno.UI.Assets");
        _ = Assembly.Load("Inno.Text.Assets");
        _ = Assembly.Load("Inno.Adapter.UI.RmlUi.Authoring");
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        m_types.Rebuild();
    }

    [Fact]
    public void ImporterPublishesValidatedUtf8Document()
    {
        const string MARKUP = "<rml><head/><body><div>Hello</div></body></rml>";
        File.WriteAllText(Path.Combine(m_assets, "Hud.rml"), MARKUP);
        using AssetLoader loader = CreateLoader();

        UIDocumentAsset document = Assert.IsType<UIDocumentAsset>(
            loader.Load(AssetPath.Project("Hud.rml"), typeof(UIDocumentAsset))
        );

        Assert.Equal(MARKUP, Assert.IsType<UIDocumentSource>(document.source).text);
        Assert.Equal(RmlUiBackend.documentLanguage, document.source.language);
        Assert.Equal(UIBackendID.rmlUI.value, document.implementationID);
    }

    [Fact]
    public void RmlFrontendScopesFontFamiliesAndHonorsNone()
    {
        var frontend = new RmlUiDocumentFrontend();
        UIDocumentAnalysis first = frontend.Analyze(
            new UIDocumentSourceFile("Hud.rml", """
            <rml><head><style>
            @font-face { font-family: Interface; src: url(Lato.ttf); font-weight: 400; }
            body { font-family: Interface; font-size: 18px; }
            .hidden { font-family: none; }
            </style></head><body/></rml>
            """)
        );
        UIDocumentAnalysis second = frontend.Analyze(
            new UIDocumentSourceFile("Other.rml", """
            <rml><head><style>
            @font-face { font-family: Interface; src: url(Lato.ttf); font-weight: 400; }
            body { font-family: Interface; }
            </style></head><body/></rml>
            """)
        );
        Assert.True(first.succeeded);
        Assert.True(second.succeeded);
        UIDocumentFontDeclaration face = Assert.Single(first.fonts);
        Assert.Equal("Lato.ttf", face.assetPath);
        Assert.Contains("font-family: " + face.family, first.text);
        Assert.DoesNotContain("@font-face", first.text);
        Assert.DoesNotContain("font-family: none", first.text);
        Assert.NotEqual(face.family, Assert.Single(second.fonts).family);
    }

    [Fact]
    public void UndeclaredFontFamilyProducesNoGlyphDraw()
    {
        using var backend = new RmlUiBackend();
        backend.RegisterFont(new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "Declared", TextFontStyle.Normal, 400));
        UIContextHandle context = backend.CreateContext(new UIContextOptions("missing-font", 320, 180));
        UIDocumentHandle document = backend.LoadDocument(
            context,
            Rml("""
            <rml><head><style>body { margin: 0; font-family: __inno_ui_undeclared; font-size: 24px; }</style></head>
            <body>Invisible text</body></rml>
            """)
        );
        backend.ShowDocument(context, document);
        backend.Update(context, EmptyInput());
        Assert.Empty(backend.Render(context).commands);
    }

    [Fact]
    public void ElementHitTestIgnoresBlankCanvasAndPointerEventsNone()
    {
        using var backend = new RmlUiBackend();
        UIContextHandle context = backend.CreateContext(new UIContextOptions("hit-test", 320, 180));
        UIDocumentHandle document = backend.LoadDocument(
            context,
            Rml("""
            <rml><head><style>
              body { margin: 0; }
              #button { position: absolute; left: 20px; top: 20px; width: 60px; height: 30px; background-color: red; }
              #ghost { position: absolute; left: 100px; top: 20px; width: 60px; height: 30px; pointer-events: none; }
            </style></head><body><div id="button"></div><div id="ghost"></div></body></rml>
            """)
        );
        backend.ShowDocument(context, document);
        backend.Update(context, EmptyInput());
        UIElementSnapshot button = Assert.Single(backend.ReadElements(0, 10)!, row => row.id == "button");
        Assert.True(button.visible && button.enabled && button.hit);
        Assert.Equal(60f, button.width);
        Assert.True(backend.HasElementAtPoint(context, new Vector2(button.left + 10f, button.top + 10f)));
        Assert.False(backend.HasElementAtPoint(context, new Vector2(120f, 30f)));
        Assert.False(backend.HasElementAtPoint(context, new Vector2(200f, 100f)));
    }

    [Fact]
    public void SwitchingDocumentFamiliesThroughNoneDoesNotReuseOldGlyphs()
    {
        using var backend = new RmlUiBackend();
        var frontend = new RmlUiDocumentFrontend();
        byte[] font = File.ReadAllBytes(FontPath());
        UIContextHandle context = backend.CreateContext(new UIContextOptions("font-switch", 320, 180));
        foreach ((string family, bool visible) in new[]
                 {
                     ("A", true),
                     ("B", true),
                     ("none", false),
                     ("A", true)
                 }
        ) {
            string face = family == "none"
                          ? string.Empty
                          : $"@font-face {{ font-family: {family}; src: url(Lato.ttf); font-weight: 400; }}";
            UIDocumentAnalysis analysis = frontend.Analyze(
                new UIDocumentSourceFile(
                    "FontSwitch.rml",
                    $"<rml><head><style>{face}body {{ margin: 0; font-family: {family}; font-size: 24px; }}</style></head><body>Visible text</body></rml>"
                )
            );
            Assert.True(analysis.succeeded);
            foreach (UIDocumentFontDeclaration declaration in analysis.fonts)
            {
                backend.RegisterFont(new UIFontRegistration(font, 0, declaration.family, declaration.style, declaration.weight));
            }
            UIDocumentHandle document = backend.LoadDocument(context, Rml(analysis.text!));
            backend.ShowDocument(context, document);
            backend.Update(context, EmptyInput());
            Assert.Equal(visible, backend.Render(context).commands.Count > 0);
            backend.CloseDocument(context, document);
        }
    }

    [Fact]
    public void CssWeightSelectsDifferentFacesOfOneDeclaredFamily()
    {
        using var backend = new RmlUiBackend();
        backend.RegisterFont(new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "WeightFamily", TextFontStyle.Normal, 400));
        backend.RegisterFont(
            new UIFontRegistration(
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "LatoLatin-Bold.ttf")),
                0,
                "WeightFamily",
                TextFontStyle.Normal,
                700
            )
        );
        UIContextHandle context = backend.CreateContext(new UIContextOptions("weight-selection", 640, 240));
        UIDocumentHandle document = backend.LoadDocument(
            context,
            Rml("""
            <rml><head><style>
              body { margin: 0; font-family: WeightFamily; font-size: 30px; }
              #regular { font-weight: 400; }
              #bold { font-weight: 700; }
            </style></head><body>
              <div id="regular">Wide letters WWW</div>
              <div id="bold">Wide letters WWW</div>
            </body></rml>
            """)
        );
        backend.ShowDocument(context, document);
        backend.Update(context, EmptyInput());
        UIRenderFrame frame = backend.Render(context);
        Assert.True(
            frame.commands.Where(command => command.texture.isValid)
                .Select(command => command.texture)
                .Distinct()
                .Count() >= 2
        );
        backend.CloseDocument(context, document);
        backend.DestroyContext(context);
    }

    [Fact]
    public void DestroyingAContextReleasesItsImportedFontArtifact()
    {
        File.Copy(FontPath(), Path.Combine(m_assets, "Lato.ttf"));
        File.WriteAllText(Path.Combine(m_assets, "Hud.rml"), """
            <rml><head><style>
              @font-face { font-family: Interface; src: url(Lato.ttf); font-weight: 400; }
              body { font-family: Interface; font-size: 24px; }
            </style></head><body>HUD</body></rml>
            """);
        using AssetLoader loader = CreateLoader();
        UIDocumentAsset document = Assert.IsType<UIDocumentAsset>(
            loader.Load(AssetPath.Project("Hud.rml"), typeof(UIDocumentAsset))
        );
        var artifacts = new RetainingArtifactLookup(loader);
        using UIModule runtime = ModuleFixture.Start<UIModule>(
            new RmlUiBackend(),
            new Inno.Runtime.Contracts.RuntimeContent(artifacts, () => Inno.References.ContentReadScope.empty)
        );
        UIContextHandle context = runtime.CreateContext(new UIContextOptions("font-retirement", 320, 180));
        UIDocumentHandle loaded = runtime.LoadDocument(context, document);
        runtime.ShowDocument(context, loaded);
        UIContextHandle second = runtime.CreateContext(new UIContextOptions("font-retirement-second", 320, 180));
        UIDocumentHandle secondDocument = runtime.LoadDocument(second, document);
        runtime.ShowDocument(second, secondDocument);
        Assert.Single(artifacts.retainedKeys);
        runtime.DestroyContext(context);
        Assert.Single(artifacts.retainedKeys);
        runtime.DestroyContext(second);
        Assert.Empty(artifacts.retainedKeys);
    }

    [Fact]
    public void SurfacesPublishAndRetireIndependentResourceStreamsFromAnImportedDocument()
    {
        File.Copy(FontPath(), Path.Combine(m_assets, "Lato.ttf"));
        File.WriteAllText(Path.Combine(m_assets, "Hud.rml"), """
            <rml><head><style>
              @font-face { font-family: Interface; src: url(Lato.ttf); }
              body { margin: 0; font-family: Interface; font-size: 18dp; }
              button { width: 120dp; height: 48dp; background-color: #3366cc; }
            </style></head><body><button id="action">Launch</button><img src="badge.png" /></body></rml>
            """);
        using AssetLoader loader = CreateLoader();
        var artifacts = new RetainingArtifactLookup(loader);
        UIDocumentAsset document = Assert.IsType<UIDocumentAsset>(
            loader.Load(AssetPath.Project("Hud.rml"), typeof(UIDocumentAsset))
        );
        using UIModule runtime = ModuleFixture.Start<UIModule>(
            new RmlUiBackend(),
            new Inno.Runtime.Contracts.RuntimeContent(artifacts, () => Inno.References.ContentReadScope.empty)
        );
        var game = new UIRenderSurface(runtime, new UIContextOptions("hud-game", 320, 180));
        var detached = new UIRenderSurface(runtime, new UIContextOptions("hud-detached", 320, 180));
        var badge = new UITextureData(1, 1, [100, 80, 60, 255]);
        foreach (UIRenderSurface view in new[] { game, detached })
        {
            runtime.RegisterTexture(view.context, "badge.png", badge);
        }
        UIDocumentHandle gameDocument = runtime.LoadDocument(game.context, document);
        UIDocumentHandle detachedDocument = runtime.LoadDocument(detached.context, document);
        runtime.ShowDocument(game.context, gameDocument);
        runtime.ShowDocument(detached.context, detachedDocument);
        detached.Resize(640, 360, 2f);

        UIRenderFrame gameFrame = game.Capture(EmptyInput());
        UIRenderFrame detachedFrame = detached.Capture(EmptyInput());
        Assert.NotEmpty(gameFrame.commands);
        Assert.NotEmpty(detachedFrame.commands);
        Assert.Contains(gameFrame.textureUpdates, static entry => entry.width == 1 && entry.height == 1);
        Assert.Contains(gameFrame.textureUpdates, static entry => entry.width > 1 && entry.height > 1);
        Assert.Single(artifacts.retainedKeys);

        UIRenderFrame retired = game.Close();
        Assert.Empty(retired.commands);
        Assert.Equal(
            gameFrame.textureUpdates.Select(static update => update.texture.value).Order(),
            retired.releasedTextures.Select(static handle => handle.value).Order()
        );
        Assert.Throws<InvalidOperationException>(() => runtime.ShowDocument(game.context, gameDocument));
        Assert.Single(artifacts.retainedKeys);
        Assert.True(runtime.SetText(detached.context, detachedDocument, "action", "Updated"));
        Assert.NotEmpty(detached.Capture(EmptyInput()).commands);
        Assert.NotEmpty(detached.Close().releasedTextures);
        Assert.Empty(artifacts.retainedKeys);
    }

    [Fact]
    public void NativeBackendBuildsGeometryAndDrainsDomEvents()
    {
        using var backend = new RmlUiBackend();
        backend.RegisterFont(new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "Lato", TextFontStyle.Normal, 400));
        UIContextHandle context = backend.CreateContext(new UIContextOptions("test", 640, 360));
        UIDocumentHandle document = backend.LoadDocument(
            context,
            Rml("""
            <rml>
              <head>
                <style>
                  body { margin: 0; font-family: Lato; font-size: 24px; }
                  #action { width: 180px; height: 64px; background-color: #3366cc; color: white; }
                  .active { background-color: #22aa66; }
                </style>
              </head>
              <body><button id="action">Launch</button></body>
            </rml>
            """)
        );
        backend.ShowDocument(context, document);

        Assert.True(backend.SetClass(context, document, "action", "active", true));
        Assert.True(backend.SetAttribute(context, document, "action", "data-state", "ready"));
        backend.Update(context, EmptyInput());
        UIRenderFrame frame = backend.Render(context);

        Assert.NotEmpty(frame.meshUpdates);
        Assert.NotEmpty(frame.commands);
        Assert.NotEmpty(frame.textureUpdates);
        backend.Update(context, EmptyInput());
        UIRenderFrame unchanged = backend.Render(context);
        Assert.Empty(unchanged.meshUpdates);
        Assert.Empty(unchanged.textureUpdates);
        Assert.NotEmpty(unchanged.commands);

        backend.Update(
            context,
            new UIInputSnapshot(
                new InputSnapshot(
                    1,
                    mousePosition: new Vector2(20f, 20f),
                    changes:
                    [
                        new InputChange(InputChangeKind.ButtonPressed, button: MouseButton.Left, position: new Vector2(20f, 20f)),
                        new InputChange(InputChangeKind.ButtonReleased, button: MouseButton.Left, position: new Vector2(20f, 20f))
                    ]
                )
            )
        );
        Assert.Contains(backend.DrainEvents(context), value => (
            value.type == UIEventType.Click && value.targetID == "action" && value.document == document
        ));

        backend.CloseDocument(context, document);
        backend.DestroyContext(context);
    }

    [Fact]
    public void HudDocumentsKeepSeparateEventsAndImageSourcesWhenOneCloses()
    {
        using AssetLoader loader = CreateLoader();
        using UIModule runtime = ModuleFixture.Start<UIModule>(
            new RmlUiBackend(),
            new Inno.Runtime.Contracts.RuntimeContent(new RetainingArtifactLookup(loader), () => Inno.References.ContentReadScope.empty)
        );
        UIContextHandle hud = runtime.hud;
        runtime.SetViewport(hud, 320, 180);
        UIDocumentHandle first = Open(20, [255, 0, 0, 255]);
        UIDocumentHandle second = Open(160, [0, 255, 0, 255]);
        runtime.UpdateHud(EmptyInput(), static _ => {});
        UIRenderFrame frame = runtime.Render(hud);
        UITextureHandle red = Assert.Single(frame.textureUpdates, entry => entry.width == 1 && entry.pixels.Span[0] == 255).texture;
        Assert.Contains(frame.textureUpdates, entry => entry.width == 1 && entry.pixels.Span[1] == 255);

        Click(40);
        Click(180);
        Assert.Contains(runtime.DrainEvents(hud, second), item => item.type == UIEventType.Click && item.document == second);
        Assert.Contains(runtime.DrainEvents(hud, first), item => item.type == UIEventType.Click && item.document == first);
        Assert.Empty(runtime.DrainEvents(hud));
        runtime.CloseDocument(hud, first);
        runtime.UpdateHud(EmptyInput(), static _ => {});
        Assert.Contains(red, runtime.Render(hud).releasedTextures);
        Click(180);
        Assert.Contains(runtime.DrainEvents(hud, second), item => item.type == UIEventType.Click);

        UIDocumentHandle Open(
            int left,
            byte[] pixels
        ) {
            UIDocumentHandle document = runtime.LoadDocument(
                hud,
                Rml($$"""
                <rml><head><style>
                body { margin: 0; }
                button { position: absolute; left: {{left}}px; top: 10px; width: 80px; height: 60px; }
                img { width: 10px; height: 10px; pointer-events: none; }
                </style></head><body><button id="action"><img src="badge.png"/></button></body></rml>
                """)
            );
            runtime.RegisterTexture(hud, "badge.png", new UITextureData(1, 1, pixels), document);
            runtime.ShowDocument(hud, document);
            return document;
        }

        void Click(int x)
        {
            var position = new Vector2(x, 30f);
            runtime.UpdateHud(
                new UIInputSnapshot(
                    new InputSnapshot(
                        1,
                        mousePosition: position,
                        changes:
                        [
                            new InputChange(InputChangeKind.ButtonPressed, button: MouseButton.Left, position: position),
                            new InputChange(InputChangeKind.ButtonReleased, button: MouseButton.Left, position: position)
                        ]
                    )
                ),
                static _ => {}
            );
        }
    }

    [Fact]
    public void OrderedClicksAndFocusLossKeepTheirOriginalMeaning()
    {
        using var backend = new RmlUiBackend();
        backend.RegisterFont(new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "Lato", TextFontStyle.Normal, 400));
        UIContextHandle context = backend.CreateContext(new UIContextOptions("ordered", 640, 360));
        UIDocumentHandle document = backend.LoadDocument(
            context,
            Rml("""
            <rml><head><style>
            body { margin: 0; font-family: Lato; font-size: 24px; }
            button { width: 180px; height: 64px; }
            </style></head><body><button id="action">Launch</button></body></rml>
            """)
        );
        backend.ShowDocument(context, document);
        backend.Update(context, EmptyInput());
        _ = backend.DrainEvents(context);
        var position = new Vector2(120f, 70f);
        var consumed = new System.Collections.Generic.List<int>();
        backend.Update(
            context,
            new UIInputSnapshot(
                new InputSnapshot(
                    1,
                    mousePosition: position,
                    changes:
                    [
                        new InputChange(InputChangeKind.ButtonPressed, button: MouseButton.Left, position: position),
                        new InputChange(InputChangeKind.ButtonReleased, button: MouseButton.Left, position: position),
                        new InputChange(InputChangeKind.ButtonPressed, button: MouseButton.Left, position: position),
                        new InputChange(InputChangeKind.ButtonReleased, button: MouseButton.Left, position: position)
                    ]
                ),
                origin: new Vector2(100f, 50f)
            ),
            consumed.Add
        );
        Assert.Equal([0, 1, 2, 3], consumed);
        Assert.Equal(2, backend.DrainEvents(context).Count(value => value.type == UIEventType.Click && value.targetID == "action"));
        backend.Update(
            context,
            new UIInputSnapshot(
                new InputSnapshot(
                    2,
                    mousePosition: new Vector2(20f, 20f),
                    changes:
                    [
                        new InputChange(InputChangeKind.ButtonPressed, button: MouseButton.Left, position: new Vector2(20f, 20f)),
                        new InputChange(InputChangeKind.FocusLost),
                        new InputChange(InputChangeKind.ButtonReleased, button: MouseButton.Left, position: new Vector2(20f, 20f))
                    ]
                )
            )
        );
        Assert.DoesNotContain(backend.DrainEvents(context), value => value.type == UIEventType.Click);
        backend.DestroyContext(context);
    }

    [Fact]
    public void MultipleBackendsAcceptTheSameGlobalFontRegistration()
    {
        byte[] font = File.ReadAllBytes(FontPath());
        using var first = new RmlUiBackend();
        using var second = new RmlUiBackend();

        first.RegisterFont(new UIFontRegistration(font, 0, "SharedLato", TextFontStyle.Normal, 400));
        second.RegisterFont(new UIFontRegistration(font, 0, "SharedLato", TextFontStyle.Normal, 400));
    }

    [Fact]
    public void WrongThreadCannotUseOrRetireTheOwningSession()
    {
        using var backend = new RmlUiBackend();
        UIContextHandle context = backend.CreateContext(new UIContextOptions("owner", 128, 128));
        Exception? createFailure = null;
        Exception? renderFailure = null;
        Exception? disposeFailure = null;
        var thread = new Thread(() =>
        {
            createFailure = Record.Exception(() =>
            {
                using var other = new RmlUiBackend();
            });
            renderFailure = Record.Exception(() => backend.Render(context));
            disposeFailure = Record.Exception(backend.Dispose);
        });
        thread.Start();
        thread.Join();

        Assert.IsType<InvalidOperationException>(createFailure);
        Assert.IsType<InvalidOperationException>(renderFailure);
        Assert.IsType<InvalidOperationException>(disposeFailure);
        backend.Update(context, EmptyInput());
        backend.DestroyContext(context);
        Assert.Throws<InvalidOperationException>(() => backend.DestroyContext(context));
        Assert.Throws<InvalidOperationException>(() => backend.Update(context, EmptyInput()));
    }

    [Fact]
    public void EarlierSessionCanCloseWhileAnotherStillRenders()
    {
        using var first = new RmlUiBackend();
        using var second = new RmlUiBackend();
        var shared = new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "Overlapping", TextFontStyle.Normal, 400);
        first.RegisterFont(shared);
        second.RegisterFont(shared);
        UIContextHandle retired = first.CreateContext(new UIContextOptions("retiring", 128, 128));
        UIContextHandle current = second.CreateContext(new UIContextOptions("active", 128, 128));
        UIDocumentHandle document = second.LoadDocument(
            current,
            Rml("""
            <rml><head><style>
              body { margin: 0; font-family: Overlapping; font-size: 16px; }
            </style></head><body>Active</body></rml>
            """)
        );
        second.ShowDocument(current, document);
        second.Update(current, EmptyInput());
        Assert.NotEmpty(second.Render(current).commands);
        Assert.Throws<InvalidOperationException>(() => first.ShowDocument(retired, document));
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Render(retired));
        Assert.Throws<InvalidOperationException>(() => second.Render(retired));
        second.Update(current, EmptyInput());
        Assert.NotEmpty(second.Render(current).commands);
    }

    [Fact]
    public void NativeBackendRetiresContextsWithLiveDocumentsAndTextures()
    {
        using var backend = new RmlUiBackend();
        backend.RegisterFont(new UIFontRegistration(File.ReadAllBytes(FontPath()), 0, "RetirementFont", TextFontStyle.Normal, 400));
        for (int index = 0; index < 8; index++)
        {
            UIContextHandle context = backend.CreateContext(new UIContextOptions($"retire-{index}", 320, 180));
            UIDocumentHandle document = backend.LoadDocument(
                context,
                Rml("""
                <rml><head><style>
                body { margin: 0; font-family: RetirementFont; font-size: 24px; }
                #panel { width: 100px; height: 50px; background-color: #3366cc; }
                </style></head><body><div id="panel">Panel</div></body></rml>
                """)
            );
            backend.ShowDocument(context, document);
            backend.Update(context, EmptyInput());
            Assert.NotEmpty(backend.Render(context).commands);

            backend.DestroyContext(context);
        }
    }

    [Fact]
    public void NativeHandlesCannotAliasAfterContextOrBackendRetirement()
    {
        UIContextHandle retired;
        UIDocumentHandle retiredDocument;
        using (var first = new RmlUiBackend())
        {
            retired = first.CreateContext(new UIContextOptions("first", 128, 128));
            retiredDocument = first.LoadDocument(retired, Rml("<rml><head/><body><div>First</div></body></rml>"));
        }

        using var second = new RmlUiBackend();
        UIContextHandle current = second.CreateContext(new UIContextOptions("second", 128, 128));
        UIDocumentHandle currentDocument = second.LoadDocument(
            current,
            Rml("<rml><head/><body><div>Second</div></body></rml>")
        );

        Assert.NotEqual(retired, current);
        Assert.NotEqual(retiredDocument, currentDocument);
        Assert.Throws<InvalidOperationException>(() => second.ShowDocument(retired, retiredDocument));
        Assert.Throws<InvalidOperationException>(() => second.ShowDocument(current, retiredDocument));
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_identityScope.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private AssetLoader CreateLoader()
        => new(m_types, m_serialization, m_identities, m_diagnostics, m_logs, m_assets, m_library);

    private static UIInputSnapshot EmptyInput() => new(InputSnapshot.empty);

    private static UIDocumentSource Rml(string text) => new(RmlUiBackend.documentLanguage, text);

    private static string FontPath() => Path.Combine(AppContext.BaseDirectory, "TestData", "LatoLatin-Regular.ttf");

    private sealed class RetainingArtifactLookup(AssetLoader loader) : AssetResidencyProvider, IAssetArtifactLookup
    {
        private readonly ArtifactRetention m_retention = new();

        public ArtifactLease AcquireArtifact(
            Guid persistentID,
            string outputName
        ) {
            ArtifactLease source = loader.AcquireArtifact(persistentID, outputName);
            try
            {
                ArtifactLease retained = m_retention.Retain(source.info, source.OpenRead);
                return CreateArtifactLease(source.info, retained.OpenRead, () =>
                {
                    retained.Dispose();
                    source.Dispose();
                });
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }

        public bool TryGetArtifact(
            Guid persistentID,
            string outputName,
            out AssetArtifactInfo? artifact
        ) => loader.TryGetArtifact(persistentID, outputName, out artifact);

        internal IReadOnlyList<AssetArtifactKey> retainedKeys => m_retention.GetRetainedKeys();
    }
}
