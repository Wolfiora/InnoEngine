using System;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestMessage(
    Guid generation,
    ProjectTestDescriptor[]? tests = null,
    EditorTestResult? result = null,
    ProjectTestOperation? operation = null
);
