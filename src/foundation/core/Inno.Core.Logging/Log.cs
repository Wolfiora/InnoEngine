using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Inno.Core.Logging;

/// <summary>
/// Writes logs with compiler-provided source locations and the current log session.
/// </summary>
/// <remarks>
/// Use <see cref="LogRouter.CreateLogger{TOwner}"/> for a logger with explicit assembly ownership.
/// </remarks>
public static class Log
{
    /// <summary>
    /// Writes a debug-level message with its source location.
    /// </summary>
    /// <param name="message">
    /// The object to log. A null value produces an empty message.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    [Conditional("DEBUG")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Debug(
        object? message,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Debug, $"{message}", null, filePath, lineNumber);

    /// <summary>
    /// Writes a formatted message at debug level with its source location.
    /// </summary>
    /// <param name="message">
    /// The composite format string.
    /// </param>
    /// <param name="arguments">
    /// The composite-format arguments. An empty or null list preserves the message verbatim.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    /// <exception cref="FormatException">
    /// The composite format string is invalid for the supplied arguments.
    /// </exception>
    [Conditional("DEBUG")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Debug(
        string message,
        IReadOnlyList<object?>? arguments,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Debug, message, arguments, filePath, lineNumber);

    /// <summary>
    /// Writes a message at informational level with its source location.
    /// </summary>
    /// <param name="message">
    /// The object to log. A null value produces an empty message.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Info(
        object? message,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Info, $"{message}", null, filePath, lineNumber);

    /// <summary>
    /// Writes a formatted message at informational level with its source location.
    /// </summary>
    /// <param name="message">
    /// The composite format string.
    /// </param>
    /// <param name="arguments">
    /// The composite-format arguments. An empty or null list preserves the message verbatim.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    /// <exception cref="FormatException">
    /// The composite format string is invalid for the supplied arguments.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Info(
        string message,
        IReadOnlyList<object?>? arguments,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Info, message, arguments, filePath, lineNumber);

    /// <summary>
    /// Writes a warning-level message with its source location.
    /// </summary>
    /// <param name="message">
    /// The object to log. A null value produces an empty message.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Warn(
        object? message,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Warn, $"{message}", null, filePath, lineNumber);

    /// <summary>
    /// Writes a formatted message at warning level with its source location.
    /// </summary>
    /// <param name="message">
    /// The composite format string.
    /// </param>
    /// <param name="arguments">
    /// The composite-format arguments. An empty or null list preserves the message verbatim.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    /// <exception cref="FormatException">
    /// The composite format string is invalid for the supplied arguments.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Warn(
        string message,
        IReadOnlyList<object?>? arguments,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Warn, message, arguments, filePath, lineNumber);

    /// <summary>
    /// Writes a message at error level with its source location.
    /// </summary>
    /// <param name="message">
    /// The object to log. A null value produces an empty message.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Error(
        object? message,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Error, $"{message}", null, filePath, lineNumber);

    /// <summary>
    /// Writes a formatted message at error level with its source location.
    /// </summary>
    /// <param name="message">
    /// The composite format string.
    /// </param>
    /// <param name="arguments">
    /// The composite-format arguments. An empty or null list preserves the message verbatim.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    /// <exception cref="FormatException">
    /// The composite format string is invalid for the supplied arguments.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Error(
        string message,
        IReadOnlyList<object?>? arguments,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Error, message, arguments, filePath, lineNumber);

    /// <summary>
    /// Writes a fatal-level message with its source location.
    /// </summary>
    /// <param name="message">
    /// The object to log. A null value produces an empty message.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fatal(
        object? message,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Fatal, $"{message}", null, filePath, lineNumber);

    /// <summary>
    /// Writes a formatted message at fatal level with its source location.
    /// </summary>
    /// <param name="message">
    /// The composite format string.
    /// </param>
    /// <param name="arguments">
    /// The composite-format arguments. An empty or null list preserves the message verbatim.
    /// </param>
    /// <param name="filePath">
    /// The caller's source file path supplied by the compiler.
    /// </param>
    /// <param name="lineNumber">
    /// The caller's source line supplied by the compiler.
    /// </param>
    /// <exception cref="FormatException">
    /// The composite format string is invalid for the supplied arguments.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fatal(
        string message,
        IReadOnlyList<object?>? arguments,
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0
    ) => LogRouter.current.Write(LogLevel.Fatal, message, arguments, filePath, lineNumber);
}
