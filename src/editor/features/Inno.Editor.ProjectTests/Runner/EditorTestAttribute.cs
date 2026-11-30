using System;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Marks a public method as a project Editor test that runs without a runtime world.
/// </summary>
/// <remarks>
/// The method takes no parameters or one <see cref="EditorTestContext"/>, returns <see langword="void"/> and fails by throwing.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class EditorTestAttribute : Attribute;
