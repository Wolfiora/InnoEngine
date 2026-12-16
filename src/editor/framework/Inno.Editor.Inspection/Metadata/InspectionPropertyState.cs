using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Scripting.Api;

namespace Inno.Editor.Inspection;

/// <summary>
/// Holds an immutable description of one inspected member without retaining its owner or plugin generation.
/// </summary>
public sealed class InspectionPropertyState
{
    /// <summary>
    /// Describes a detached property whose writes require a versioned command.
    /// </summary>
    /// <param name="name">
    /// Exact serialized property key.
    /// </param>
    public InspectionPropertyState(string name)
        : this(name, name, string.Empty, true, true, null, null, []) {}

    /// <summary>
    /// Creates an independently owned description from detached metadata.
    /// </summary>
    /// <param name="name">
    /// The exact serialized property key.
    /// </param>
    /// <param name="label">
    /// The captured label.
    /// </param>
    /// <param name="tooltip">
    /// The captured help text.
    /// </param>
    /// <param name="isVisible">
    /// The evaluated visibility.
    /// </param>
    /// <param name="isReadOnly">
    /// Whether this view allows assignment.
    /// </param>
    /// <param name="minimum">
    /// The captured lower bound.
    /// </param>
    /// <param name="maximum">
    /// The captured upper bound.
    /// </param>
    /// <param name="conditionMembers">
    /// Sibling keys referenced by visibility conditions.
    /// </param>
    [ScriptingApiIgnore]
    public InspectionPropertyState(
        string name,
        string label,
        string tooltip,
        bool isVisible,
        bool isReadOnly,
        double? minimum,
        double? maximum,
        IReadOnlyList<string> conditionMembers
    ) {
        this.name = name;
        this.label = label;
        this.tooltip = tooltip;
        this.isVisible = isVisible;
        this.isReadOnly = isReadOnly;
        this.minimum = minimum;
        this.maximum = maximum;
        this.conditionMembers = System.Array.AsReadOnly(conditionMembers.ToArray());
    }

    /// <summary>
    /// Gets the exact member name used by authoring queries.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets the declared label, or the member name when no label is declared.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets declared help text, or an empty string when no help is declared.
    /// </summary>
    public string tooltip { get; }

    /// <summary>
    /// Gets whether the standard annotation conditions allow displaying the member.
    /// </summary>
    public bool isVisible { get; }

    /// <summary>
    /// Gets whether the owning contract or an annotation forbids assignment.
    /// </summary>
    public bool isReadOnly { get; }

    /// <summary>
    /// Gets the inclusive numeric lower bound, or null when none is declared.
    /// </summary>
    public double? minimum { get; }

    /// <summary>
    /// Gets the inclusive numeric upper bound, or null when none is declared.
    /// </summary>
    public double? maximum { get; }

    /// <summary>
    /// Gets the sibling member names read by the declared show and hide conditions, in declaration order.
    /// Changing one of these members can change <see cref="isVisible"/>; the list is empty when no condition is declared.
    /// </summary>
    public IReadOnlyList<string> conditionMembers { get; }

    /// <summary>
    /// Checks the declared inclusive numeric bounds for an already decoded value.
    /// </summary>
    /// <param name="value">
    /// The proposed value in its declared type.
    /// </param>
    /// <returns>
    /// Whether the declared range permits the value.
    /// </returns>
    [ScriptingApiIgnore]
    public bool AllowsValue(object? value)
    {
        if ((minimum is null && maximum is null) || value is not IConvertible number || value is string or bool)
        {
            return true;
        }
        double scalar = number.ToDouble(CultureInfo.InvariantCulture);
        return double.IsFinite(scalar) && !(scalar < minimum || scalar > maximum);
    }
}
