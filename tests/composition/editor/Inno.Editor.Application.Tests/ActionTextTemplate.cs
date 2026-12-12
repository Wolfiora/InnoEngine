using System.Text;
using Inno.Assets;
using Inno.Editor.Assets;

namespace Inno.Editor.Application.Tests;

[AssetCreationMenu("tests.action-text", "Test Text", ".txt", "Action Text", showInCreateMenu = false)]
public sealed class ActionTextTemplate : AssetCreationTemplate<TextAsset>
{
    public override byte[] Encode(
        AssetCreationContext context,
        AssetObject asset
    ) => Encoding.UTF8.GetBytes("Created through the shared action.");
}
