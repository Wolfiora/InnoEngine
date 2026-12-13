using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Cli;

namespace Inno.Build.Cli.Integration.Tests;

public sealed class ProjectCommandSourceTests
{
    private readonly BuildApplication m_buildApplication = new();

    [Fact]
    public async Task InvalidExplicitSourceIsRejectedBeforeToolsAndProjectStateAreCreated()
    {
        string owner = Path.Combine(Path.GetTempPath(), "InnoProjectCommandSources", Guid.NewGuid().ToString("N"));
        string project = Path.Combine(owner, "Project");
        string output = Path.Combine(owner, "Scripts");
        Directory.CreateDirectory(owner);
        TextWriter previous = Console.Error;
        using var errors = new StringWriter();
        try
        {
            Console.SetError(errors);
            int result = await m_buildApplication.RunAsync(
                [
                    "scripts",
                    "--engine-root",
                    owner,
                    "--project",
                    project,
                    "--output",
                    output
                ],
                CancellationToken.None
            );

            Assert.Equal(1, result);
            Assert.Contains("Engine checkout is unavailable", errors.ToString());
            Assert.Contains(owner, errors.ToString());
            Assert.False(Directory.Exists(project));
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            Console.SetError(previous);
            Directory.Delete(owner, recursive: true);
        }
    }
}
