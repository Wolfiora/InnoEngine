using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorHistoryHandler(ShaderFunctionDocuments.HISTORY)]
internal sealed class ShaderFunctionDraftHistory(ShaderFunctionDocuments documents) : AssetTextDraftHistory(documents);
