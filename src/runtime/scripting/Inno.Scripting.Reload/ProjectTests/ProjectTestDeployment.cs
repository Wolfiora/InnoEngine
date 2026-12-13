using System;
using System.Collections.Generic;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

internal sealed record ProjectTestDeployment(
    Guid generation,
    string directory,
    IReadOnlyDictionary<string, string> artifacts,
    ScriptExecutionModule[] modules
);
