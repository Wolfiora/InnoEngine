using System.Linq;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ParameterDescriptionsUseFiniteCoreMetadataWithoutConstructingArguments()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        int before = ActionSchemaArgument.constructionCount;
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe("tests.schema"));
        Assert.Equal(before, ActionSchemaArgument.constructionCount);
        EditorActionValueContract root = Assert.Single(
            descriptor.parameterContracts.Where(value => value.contract == descriptor.argumentContract)
        );
        Assert.Equal(EditorActionValueKind.Object, root.kind);
        Assert.Equal(root.contract, Assert.Single(root.members.Where(value => value.name == "child")).contract);
        Assert.DoesNotContain(root.members, static value => value.name == "transient");
        EditorActionValueMember output = Assert.Single(root.members.Where(static value => value.name == "outputOnly"));
        Assert.True(output.canEncode);
        Assert.False(output.canDecode);
        Assert.Single(descriptor.parameterContracts.Where(static value => value.kind == EditorActionValueKind.TypeReference));
        Assert.Single(descriptor.parameterContracts.Where(static value => value.kind == EditorActionValueKind.Nullable));
        EditorActionValueContract sequence = Assert.Single(
            descriptor.parameterContracts.Where(static value => value.kind == EditorActionValueKind.Sequence)
        );
        Assert.Contains(
            descriptor.parameterContracts,
            value => value.contract == sequence.elementContract && value.kind == EditorActionValueKind.Text
        );
        Assert.Equal(
            descriptor.parameterContracts.Count,
            descriptor.parameterContracts.Select(static value => value.contract).Distinct().Count()
        );
        host.Dispose();
        Assert.Equal(5, root.members.Count);
    }

    [Fact]
    public void BuiltInAssetArgumentsDescribeTheirExplicitFields()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionDescriptor create = Assert.Single(host.interactions.Describe(AssetActionIDs.C_CREATE_ASSET));
        EditorActionValueContract argument = Assert.Single(
            create.parameterContracts.Where(value => value.contract == create.argumentContract)
        );
        Assert.Equal(new[] { "directory", "template" }, argument.members.Select(static value => value.name));
        Assert.All(argument.members, static value => Assert.True(value.canEncode && value.canDecode));
        Assert.Empty(Assert.Single(host.interactions.Describe("editor/undo")).parameterContracts);
    }
}
