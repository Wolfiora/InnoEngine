using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Client;

namespace Inno.Testing.Discovery;

/// <summary>
/// Records completed test cases independently of diagnostic messages and test output.
/// </summary>
[ExtensionUri("logger://inno/progress/v1")]
[FriendlyName("InnoProgress")]
public sealed class TestProgressLogger : ITestLoggerWithParameters
{
    /// <exception cref="ArgumentException">
    /// The logger requires the parameterized overload with an explicit progress path.
    /// </exception>
    /// <inheritdoc/>
    public void Initialize(
        TestLoggerEvents events,
        string testRunDirectory
    ) => throw new ArgumentException("Execution requires an explicit progress path.");

    /// <exception cref="ArgumentException">
    /// The Progress parameter is missing or does not identify an absolute output path.
    /// </exception>
    /// <inheritdoc/>
    public void Initialize(
        TestLoggerEvents events,
        Dictionary<string, string?> parameters
    ) {
        if (!parameters.TryGetValue("Progress", out string? path) || !Path.IsPathFullyQualified(path ?? string.Empty))
        {
            throw new ArgumentException("Execution requires an absolute progress path.");
        }

        var sync = new object();
        events.TestResult += (
            _,
            result
        ) =>
        {
            lock (sync)
            {
                File.AppendAllText(path!, result.Result.TestCase.FullyQualifiedName + "\n");
            }
        };
    }
}
