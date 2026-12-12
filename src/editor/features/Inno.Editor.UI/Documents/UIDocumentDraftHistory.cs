using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.UI;

[EditorHistoryHandler(UIDocumentDrafts.HISTORY)]
internal sealed class UIDocumentDraftHistory(UIDocumentDrafts documents) : AssetTextDraftHistory(documents);
