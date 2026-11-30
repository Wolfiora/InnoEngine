using System;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Signals a failed project test assertion.
/// </summary>
/// <param name="message">
/// The failure message.
/// </param>
public sealed class TestFailedException(string message) : Exception(message);
