using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Inno.Editor.Annotations;
using Inno.Scripting.Api;

using InspectionRangeAttribute = Inno.Editor.Annotations.RangeAttribute;

namespace Inno.Editor.Inspection;

/// <summary>
/// Reads authoring metadata without creating a presentation context or retaining inspected objects.
/// </summary>
/// <remarks>
/// Call on the owning editor thread. Returned descriptions contain only neutral values. Reflected members
/// and attributes are borrowed from the current type generation and must not survive its retirement.
/// </remarks>
public sealed class InspectionMetadata
{
    private const BindingFlags DECLARED_MEMBERS = BindingFlags.Instance | BindingFlags.Public
                                                  | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly ConditionalWeakTable<Type, TypeMembers> MEMBERS = new();
    private static readonly ConditionalWeakTable<MemberInfo, AttributesBox> ATTRIBUTES = new();

    private readonly InspectorConditionEvaluator m_inspectorConditionEvaluator = new();

    /// <summary>
    /// Resolves a declared member, including inherited non-public members, for a presentation adapter.
    /// </summary>
    /// <param name="ownerType">
    /// The current-generation type being inspected.
    /// </param>
    /// <param name="memberName">
    /// The exact declared member name.
    /// </param>
    /// <returns>
    /// The borrowed member, or null when it does not exist.
    /// </returns>
    [ScriptingApiIgnore]
    public MemberInfo? Resolve(
        Type ownerType,
        string memberName
    ) {
        ArgumentNullException.ThrowIfNull(ownerType);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        return MEMBERS.GetValue(ownerType, static type => new TypeMembers(type)).members
            .GetValueOrDefault(memberName);
    }

    /// <summary>
    /// Reads immutable ordered metadata for a current-generation member.
    /// </summary>
    /// <param name="member">
    /// The borrowed reflected member.
    /// </param>
    /// <returns>
    /// A read-only list of borrowed attributes, valid only while the declaring generation is active.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<Attribute> GetAttributes(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return ATTRIBUTES.GetValue(member, static value => new AttributesBox(value)).attributes;
    }

    /// <summary>
    /// Checks whether the current declaration explicitly allows paused Play editing.
    /// </summary>
    /// <param name="ownerType">
    /// The current declaration owning the serialized member.
    /// </param>
    /// <param name="memberName">
    /// The exact declared member name.
    /// </param>
    /// <returns>
    /// Whether the member has the Play editing annotation, before applying other permissions.
    /// </returns>
    [ScriptingApiIgnore]
    public bool IsPlayEditable(
        Type ownerType,
        string memberName
    ) => Resolve(ownerType, memberName) is { } member && GetAttributes(member).Any(static item => item is PlayEditableAttribute);

    /// <summary>
    /// Reads the standard visibility, editability and value constraints of an authoring member.
    /// </summary>
    /// <param name="owner">
    /// The borrowed current-generation instance; no reference to it is retained.
    /// </param>
    /// <param name="memberName">
    /// The exact declared member name.
    /// </param>
    /// <param name="readOnly">
    /// Whether the owning serialization or document contract already forbids assignment.
    /// </param>
    /// <returns>
    /// An independently owned neutral description. A missing member throws rather than selecting another member.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The member or a referenced condition cannot be read.
    /// </exception>
    public InspectionPropertyState Describe(
        object owner,
        string memberName,
        bool readOnly = false
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        return Describe(owner.GetType(), memberName, owner, readOnly);
    }

    /// <summary>
    /// Describes a detached declaration without invoking conditions on an unbound script instance.
    /// </summary>
    /// <param name="ownerType">
    /// Declaring component or system.
    /// </param>
    /// <param name="memberName">
    /// Exact serialized name.
    /// </param>
    /// <returns>
    /// Static constraints and the sibling keys needed to evaluate conditional visibility.
    /// </returns>
    [ScriptingApiIgnore]
    public InspectionPropertyState DescribeDeclaration(
        Type ownerType,
        string memberName
    ) => Describe(ownerType, memberName, null, false);

    /// <summary>
    /// Evaluates an annotation condition against a sibling value without presentation services.
    /// </summary>
    /// <param name="owner">
    /// The borrowed inspected instance.
    /// </param>
    /// <param name="memberName">
    /// The exact sibling member name.
    /// </param>
    /// <param name="condition">
    /// The declared neutral comparison.
    /// </param>
    /// <param name="expected">
    /// The comparison operand, when required.
    /// </param>
    /// <returns>
    /// Whether the condition holds for the current value.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The sibling member cannot be read.
    /// </exception>
    public bool MatchesCondition(
        object owner,
        string memberName,
        InspectorCondition condition,
        object? expected
    ) {
        object? value = owner is IReadOnlyDictionary<string, object?> snapshot
                        ? snapshot[memberName]
                        : ReadSiblingValue(owner, memberName);
        return m_inspectorConditionEvaluator.Evaluate(value, condition, expected);
    }

    /// <summary>
    /// Reads one sibling field or property for current-generation metadata evaluation.
    /// </summary>
    /// <param name="owner">
    /// The borrowed inspected instance.
    /// </param>
    /// <param name="memberName">
    /// The exact sibling member name.
    /// </param>
    /// <returns>
    /// The borrowed value; it must not be retained across generation retirement.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The member is absent, indexed or unreadable.
    /// </exception>
    [ScriptingApiIgnore]
    public object? ReadSiblingValue(
        object owner,
        string memberName
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        MemberInfo? member = Resolve(owner.GetType(), memberName);
        return member switch
        {
            FieldInfo field => field.GetValue(owner),
            PropertyInfo property when property.GetIndexParameters().Length == 0 && property.GetGetMethod(true) is not null
                => property.GetValue(owner),
            _ => throw new InvalidOperationException($"Inspection condition member '{memberName}' is not readable.")
        };
    }

    private InspectionPropertyState Describe(
        Type ownerType,
        string memberName,
        object? owner,
        bool readOnly
    ) {
        MemberInfo member = Resolve(ownerType, memberName)
                            ?? throw new InvalidOperationException($"Inspection member '{memberName}' does not exist.");
        string label = GetLabel(member) ?? memberName;
        string tooltip = string.Empty;
        string? diagnostic = null;
        bool visible = true;
        double? minimum = null;
        double? maximum = null;
        List<string> conditionMembers = [];
        foreach (Attribute attribute in GetAttributes(member))
        {
            switch (attribute)
            {
                case BrowsableAttribute { Browsable: false }:
                    visible = false;
                    break;
                case InspectorReadOnlyAttribute:
                    readOnly = true;
                    break;
                case ShowIfAttribute condition:
                    conditionMembers.Add(condition.memberName);
                    visible &= Matches(condition.memberName, condition.condition, condition.expectedValue, false);
                    break;
                case HideIfAttribute condition:
                    conditionMembers.Add(condition.memberName);
                    visible &= Matches(condition.memberName, condition.condition, condition.expectedValue, true);
                    break;
                case TooltipAttribute help:
                    tooltip = help.text;
                    break;
                case InspectionRangeAttribute range:
                    minimum = range.minimum;
                    maximum = range.maximum;
                    break;
            }
        }
        if (diagnostic is not null)
        {
            tooltip = tooltip.Length == 0 ? diagnostic : tooltip + Environment.NewLine + diagnostic;
        }
        return new InspectionPropertyState(
            memberName,
            label,
            tooltip,
            visible,
            readOnly,
            minimum,
            maximum,
            conditionMembers.Count == 0 ? [] : conditionMembers.AsReadOnly()
        );

        bool Matches(
            string name,
            InspectorCondition comparison,
            object? expected,
            bool hide
        ) {
            if (owner is null) return true;
            try
            {
                return MatchesCondition(owner, name, comparison, expected) != hide;
            }
            catch (Exception failure) when (failure is TargetInvocationException or InvalidOperationException or AmbiguousMatchException)
            {
                diagnostic ??= $"Could not evaluate Inspector condition '{name}': {failure.GetBaseException().Message}";
                return true;
            }
        }
    }

    private string? GetLabel(MemberInfo member)
    {
        IReadOnlyList<Attribute> attributes = GetAttributes(member);
        return attributes.OfType<InspectorNameAttribute>().LastOrDefault()?.name
               ?? attributes.OfType<DisplayNameAttribute>().LastOrDefault()?.DisplayName;
    }

    private sealed class AttributesBox
    {
        internal AttributesBox(MemberInfo member)
        {
            this.attributes = Array.AsReadOnly(BuildAttributes(member));
        }

        internal IReadOnlyList<Attribute> attributes { get; }

        private static Attribute[] BuildAttributes(MemberInfo member)
            => member.GetCustomAttributes(inherit: true)
                .OfType<Attribute>()
                .Select(static (
                    attribute,
                    index
                ) => new OrderedAttribute(
                    attribute,
                    attribute is InspectorPresentationAttribute presentation
                    ? presentation.order
                    : 0,
                    index
                ))
                .OrderBy(static value => value.order)
                .ThenBy(static value => value.index)
                .Select(static value => value.attribute)
                .ToArray();
    }

    private sealed class TypeMembers
    {
        internal TypeMembers(Type runtimeType)
        {
            var hierarchy = new Stack<Type>();
            for (Type? type = runtimeType; type is not null && type != typeof(object); type = type.BaseType)
            {
                hierarchy.Push(type);
            }
            var result = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
            while (hierarchy.Count > 0)
            {
                foreach (MemberInfo member in hierarchy.Pop().GetMembers(DECLARED_MEMBERS))
                {
                    if (member is FieldInfo or PropertyInfo)
                    {
                        result[member.Name] = member;
                    }
                }
            }
            this.members = result;
        }

        internal IReadOnlyDictionary<string, MemberInfo> members { get; }
    }

    private readonly record struct OrderedAttribute(
        Attribute attribute,
        int order,
        int index
    );
}
