using System;

namespace Inno.Editor.Scripting;

internal sealed record SourceDefinition(
    string path,
    int offset,
    int length
);
