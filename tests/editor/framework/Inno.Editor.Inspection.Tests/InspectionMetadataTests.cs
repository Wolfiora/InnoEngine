using System;
using System.Linq;
using Xunit;
using Inno.Editor.Annotations;

using InspectionRangeAttribute = Inno.Editor.Annotations.RangeAttribute;

namespace Inno.Editor.Inspection.Tests;

public sealed class InspectionMetadataTests
{
    [Fact]
    public void QueriesAnnotationsWithoutLoadingPresentationAndOwnsItsResult()
    {
        var owner = new InspectedValue();
        InspectionPropertyState before = InspectionMetadata.Describe(owner, nameof(InspectedValue.amount));
        Assert.False(before.isVisible);
        Assert.Equal("Amount", before.label);
        Assert.Equal("Allowed amount.", before.tooltip);
        Assert.Equal(2, before.minimum);
        Assert.Equal(8, before.maximum);
        owner.enabled = true;
        InspectionPropertyState after = InspectionMetadata.Describe(owner, nameof(InspectedValue.amount));
        Assert.True(after.isVisible);
        Assert.False(before.isVisible);
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name),
            name => name is not null && name.Contains("Avalonia", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ReadOnlyConditionsAreIndependentOfRenderingAndCannotRelaxOwnerRestrictions()
    {
        var owner = new InspectedValue();
        Assert.True(InspectionMetadata.Describe(owner, nameof(InspectedValue.locked)).isReadOnly);
        Assert.True(InspectionMetadata.Describe(owner, nameof(InspectedValue.amount), readOnly: true).isReadOnly);
        Assert.False(InspectionMetadata.Describe(owner, nameof(InspectedValue.amount)).isReadOnly);
    }

    [Fact]
    public void ResolvesInheritedPrivateConditionsAndRejectsMissingMembers()
    {
        var owner = new InspectedValue();
        Assert.True(InspectionMetadata.MatchesCondition(owner, "available", InspectorCondition.Truthy, null));
        Assert.Throws<InvalidOperationException>(() => InspectionMetadata.Describe(owner, "missing"));
        Assert.Throws<InvalidOperationException>(
            () => InspectionMetadata.MatchesCondition(owner, "missing", InspectorCondition.Truthy, null)
        );
    }

    private abstract class InspectedBase
    {
        private bool available => true;
    }

    private sealed class InspectedValue : InspectedBase
    {
        public bool enabled { get; set; }

        [ShowIf(nameof(enabled))]
        [InspectorName("Amount")]
        [Tooltip("Allowed amount.")]
        [InspectionRange(2, 8)]
        public int amount { get; set; }

        [InspectorReadOnly]
        public int locked { get; set; }
    }
}
