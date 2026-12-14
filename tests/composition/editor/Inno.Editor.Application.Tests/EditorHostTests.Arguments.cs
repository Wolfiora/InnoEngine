using System.Linq;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void BuiltInAssetArgumentsDescribeTheirExplicitFields()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionDescriptor create = Assert.Single(host.interactions.Describe(AssetActionIDs.CREATE_ASSET));
        EditorActionValueContract argument = Assert.Single(
            create.parameterContracts.Where(value => value.contract == create.argumentContract)
        );
        Assert.Equal(new[] { "directory", "template" }, argument.members.Select(static value => value.name));
        Assert.All(argument.members, static value => Assert.True(value.canEncode && value.canDecode));
        Assert.Empty(Assert.Single(host.interactions.Describe("editor/undo")).parameterContracts);
    }
}
