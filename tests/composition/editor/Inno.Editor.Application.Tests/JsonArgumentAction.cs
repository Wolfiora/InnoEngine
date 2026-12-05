using System;
using System.Collections.Generic;
using System.Globalization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests/json-argument")]
public sealed class JsonArgumentAction : EditorArgumentAction<JsonArgument>
{
    protected override EditorActionResult Execute(EditorActionArgumentContext<JsonArgument> context)
        => EditorActionResult.SuccessWithValues(new Dictionary<string, string>
        {
            ["value"] = context.argument.values.GetValueOrDefault("value").ToString(CultureInfo.InvariantCulture),
            ["data"] = Convert.ToHexString(context.argument.data),
            ["number"] = context.argument.number.ToString(CultureInfo.InvariantCulture),
            ["visibility"] = context.argument.visibility.ToString(),
            ["optional"] = context.argument.optional?.ToString(CultureInfo.InvariantCulture) ?? "null",
            ["type"] = context.argument.type.stableID.ToString("D"),
            ["child"] = context.argument.child?.optional?.ToString(CultureInfo.InvariantCulture) ?? "null"
        });
}
