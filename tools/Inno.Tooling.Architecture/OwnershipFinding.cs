using Microsoft.CodeAnalysis;

namespace Inno.Tooling.Architecture;

internal sealed record OwnershipFinding(
    string path,
    int line,
    string rule,
    string owner,
    string message
) {
    internal OwnershipFinding(
        Location location,
        string rule,
        string owner,
        string message
    ) : this(location.GetLineSpan().Path, location.GetLineSpan().StartLinePosition.Line + 1, rule, owner, message) {}

    internal string diagnostic => $"{path}:{line}: {rule}: {owner}: {message}";
}
