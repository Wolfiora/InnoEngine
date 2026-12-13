using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed class EditorExtensionDiscovery
{
    internal bool CanDiscover(Type type)
        => !type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(static metadata => metadata.Key == "Inno.ScriptScope" && metadata.Value == "Tests");
}
