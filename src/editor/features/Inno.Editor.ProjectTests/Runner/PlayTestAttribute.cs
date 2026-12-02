using System;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Marks a public method as a project Play test that runs against a paused, seeded preview world.
/// </summary>
/// <remarks>
/// The declaring class and method must not contain unbound generic parameters. A static method needs no instance. An instance
/// method requires a concrete class with a public parameterless constructor. The method must be synchronous, takes one
/// <see cref="PlayTestContext"/>, returns <see langword="void"/> and fails by throwing. Async methods, including
/// <see langword="async"/> <see langword="void"/>, are invalid. Invalid declarations are reported as failed tests and are not
/// invoked.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PlayTestAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the name of the open Edit scene to preview; empty selects the first open scene.
    /// </summary>
    public string scene { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the random seed of the preview world.
    /// </summary>
    public int randomSeed { get; set; } = 1;
}
