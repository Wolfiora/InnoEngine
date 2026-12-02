using System;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Marks a public method as a project Editor test that runs without a runtime world.
/// </summary>
/// <remarks>
/// The declaring class and method must not contain unbound generic parameters. A static method needs no instance. An instance
/// method requires a concrete class with a public parameterless constructor. The method must be synchronous, takes no
/// parameters or one <see cref="EditorTestContext"/>, returns <see langword="void"/> and fails by throwing. Async methods,
/// including <see langword="async"/> <see langword="void"/>, are invalid. Invalid declarations are reported as failed tests
/// and are not invoked.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class EditorTestAttribute : Attribute;
