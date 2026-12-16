using System.IO;
using System.Linq;
using System.Reflection;
using Inno.Adapter.Modules.DotNet;
using Inno.Engine.Default;
using Inno.Testing.Content;

namespace Inno.Runtime.Tests;

internal sealed class PlayerCodeFixture
{
    internal PlayerCodeFixture()
    {
        // The static activator classifies its game assembly process-wide. Keep the test host's own domain intact.
        Assembly tests = typeof(PlayerCodeFixture).Assembly;
        Assembly content = typeof(ContentTestStore).Assembly;
        this.game = Assembly.Load(File.ReadAllBytes(content.Location));
        // Keep engine test probes out of game code, including intentionally invalid module declarations.
        using var source = new DotNetAssemblyCatalogSource(tests, typeof(DefaultEngine).Assembly);
        this.modules = new StaticAssemblyCatalogSource(
            source.GetAssemblies().Where(assembly => assembly != tests && assembly != content).ToArray(),
            source.GetSharedAssemblies().Where(source.IsFrameworkAssembly).ToArray()
        );
    }

    internal Assembly game { get; }
    internal StaticAssemblyCatalogSource modules { get; }
}
