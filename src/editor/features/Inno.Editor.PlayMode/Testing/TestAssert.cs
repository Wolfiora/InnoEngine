using System;
using System.Collections.Generic;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Reports project test failures with readable messages.
/// </summary>
public static class TestAssert
{
    /// <summary>
    /// Fails unless a condition holds.
    /// </summary>
    /// <param name="condition">The condition that must hold.</param>
    /// <param name="message">The failure message.</param>
    public static void True(bool condition, string message = "Expected true.")
    {
        if (!condition)
        {
            throw new TestFailedException(message);
        }
    }

    /// <summary>
    /// Fails unless two values are equal.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="expected">The expected value.</param>
    /// <param name="actual">The actual value.</param>
    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new TestFailedException($"Expected {expected}, but was {actual}.");
        }
    }

    /// <summary>
    /// Fails unconditionally.
    /// </summary>
    /// <param name="message">The failure message.</param>
    public static void Fail(string message) => throw new TestFailedException(message);
}

/// <summary>
/// Signals a failed project test assertion.
/// </summary>
/// <param name="message">The failure message.</param>
public sealed class TestFailedException(string message) : Exception(message);
