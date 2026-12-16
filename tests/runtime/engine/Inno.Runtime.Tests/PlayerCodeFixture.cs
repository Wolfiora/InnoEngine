using System.IO;
using System.Linq;
using System.Reflection;
using Inno.Adapter.Modules.DotNet;

namespace Inno.Runtime.Tests;

internal sealed class PlayerCodeFixture
{
    internal PlayerCodeFixture()
    {
        // The static activator classifies its game assembly process-wide. Keep the test host's own domain intact.
        Assembly tests = typeof(PlayerCodeFixture).Assembly;
        this.game = Assembly.Load(File.ReadAllBytes(tests.Location));
        using var source = new DotNetAssemblyCatalogSource(tests);
        this.modules = new StaticAssemblyCatalogSource(
            source.GetAssemblies().Where(assembly => assembly != tests).ToArray(),
            source.GetSharedAssemblies().Where(source.IsFrameworkAssembly).ToArray()
        );
    }

    internal Assembly game { get; }
    internal StaticAssemblyCatalogSource modules { get; }
}
