using System;
using Inno.UI;
using Inno.UI.Assets;

namespace Inno.Editor.Features.Tests;

public sealed class PlainHUDFrontend : IUIDocumentFrontend
{
    public UIDocumentLanguageID languageID { get; } = new("tests.ui-language.plain-hud");

    public UIDocumentAnalysis Analyze(UIDocumentSourceFile source)
        => source.text.StartsWith("hud|", StringComparison.Ordinal)
           ? new UIDocumentAnalysis(source.text[4..].Trim(), [])
           : new UIDocumentAnalysis(null, [new UIDocumentDiagnostic("HUD_HEADER", "Expected the hud| header.", 1, 1)]);
}
