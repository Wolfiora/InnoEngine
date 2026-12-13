using System;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestDescriptor(
    EditorTestSnapshot snapshot,
    int seed,
    string? declarationFailure
);
