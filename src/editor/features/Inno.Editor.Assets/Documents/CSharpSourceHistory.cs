using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorHistoryHandler(CSharpSourceDocuments.HISTORY)]
internal sealed class CSharpSourceHistory(CSharpSourceDocuments documents) : AssetTextDraftHistory(documents);
