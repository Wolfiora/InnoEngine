using System.Collections.Generic;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Identifies the Avalonia host assemblies available to Editor scripts.
/// </summary>
public sealed class AvaloniaScriptReferences
{
    /// <summary>
    /// Gets the exact host-owned Avalonia assemblies shared with presentation scripts.
    /// </summary>
    public IReadOnlyList<Assembly> hostAssemblies { get; } = System.Array.AsReadOnly<Assembly>([
        typeof(StyledElement).Assembly,
        typeof(UserControl).Assembly,
        typeof(Binding).Assembly,
        typeof(AvaloniaXamlLoader).Assembly
    ]);
}
