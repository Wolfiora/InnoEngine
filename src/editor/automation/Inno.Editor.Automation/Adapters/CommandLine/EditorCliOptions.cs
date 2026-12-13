using System;
using System.Collections.Generic;
using System.IO;

namespace Inno.Editor.Automation;

internal sealed record EditorCliOptions(
    string command,
    string discovery,
    Guid sessionID,
    string? file,
    bool mcp,
    TimeSpan timeout
);
