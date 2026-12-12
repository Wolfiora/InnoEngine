using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline.Tests;

[AssetChildContributor(ID)]
internal sealed class TextChildContributor : AssetChildContributor<TextAsset>
{
    internal const string ID = "inno.tests.text-child";
    private static readonly Guid CHILD_ID = new("10961399-1b71-4fd0-bdfb-fdd1dea19a1c");

    public override ISerializable CreateSettings() => new ConfiguredSettings();

    protected override ValueTask ContributeAsync(
        AssetChildContext context,
        IAssetChildWriter children,
        CancellationToken cancellationToken
    ) {
        ConfiguredSettings settings = (ConfiguredSettings)context.settings!;
        if (settings.multiplier != 1)
        {
            string text = Encoding.UTF8.GetString(context.ReadPrimaryOutput("runtime")!.Value.Span);
            children.Add(
                CHILD_ID,
                new MutableAsset { value = text },
                new AssetChildPresentation(settings.multiplier.ToString()),
                deploymentScope: AssetDeploymentScope.AuthoringOnly
            );
        }
        return ValueTask.CompletedTask;
    }
}
