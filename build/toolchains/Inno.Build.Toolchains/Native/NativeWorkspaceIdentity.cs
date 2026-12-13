using System;
using System.IO;
using System.Linq;

namespace Inno.Build.Toolchains;

internal sealed class NativeWorkspaceIdentity
{
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();

    internal string Create(
        NativeBuildContext context,
        NativeBuildRecipe recipe,
        NativeInputSnapshot snapshot
    ) {
        string[] tools = (recipe.toolchain ?? context.toolchain)?.inputPaths.Select(Path.GetFullPath).ToArray() ?? [];
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var configuration = new NativeInputSnapshot(
            snapshot.entries.Where(entry => tools.Any(tool => (
                string.Equals(entry.physicalPath, tool, comparison)
                || entry.physicalPath.StartsWith(Path.TrimEndingDirectorySeparator(tool) + Path.DirectorySeparatorChar, comparison)
            )))
        );
        var bindings = new NativeBindingInputPaths(context);
        return m_nativeBuildFingerprint.Create(
            recipe.declarations
                .Where(static value => !value.StartsWith("bindings=", StringComparison.Ordinal))
                .Select(bindings.NormalizeDeclaration)
                .Prepend("executionRoot=" + (context.toolchain?.host.services.workspaces.identity ?? "physical"))
                .Prepend(context.configuration)
                .Prepend(recipe.targetID)
                .Prepend("workspace"),
            configuration
        );
    }
}
