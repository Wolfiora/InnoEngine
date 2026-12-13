using System;

namespace Inno.Editor.ProjectTests;

internal sealed record ProjectTestInvocation(
    Guid generation,
    string id,
    byte[][] scenes,
    Guid? activeScene,
    ulong outputGeneration
);
