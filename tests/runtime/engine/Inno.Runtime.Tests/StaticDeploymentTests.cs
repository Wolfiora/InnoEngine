using System;
using System.IO;
using Xunit;
using Inno.Extensibility.Modules;
using Inno.Runtime;

namespace Inno.Runtime.Tests;

public sealed class StaticDeploymentTests
{
    [Fact]
    public void LinkedIdentityRejectsDifferentCodeBeforeModuleActivation()
    {
        var linked = new GameCodeDeployment([CreateModule("Game", "Game.Code", 'a')]);
        var replaced = new GameCodeDeployment([CreateModule("Game", "Game.Code", 'b')]);
        Assert.Throws<InvalidDataException>(() => replaced.ValidateMatches(linked));
        linked.ValidateMatches(new GameCodeDeployment([CreateModule("Game", "Game.Code", 'a')]));
    }

    [Fact]
    public void ClosureRejectsSharedAssemblyOwnersAndMissingUpstreamModules()
    {
        Assert.Throws<InvalidDataException>(() => new GameCodeDeployment([
            CreateModule("One", "Shared.Code", 'a'),
            CreateModule("Two", "Shared.Code", 'a')
        ]));
        var missing = new GameCodeModule(
            "Game",
            AssemblyDomain.InnoScripting,
            [new GameCodeAssembly("Game.Code", new string('a', 64))],
            ["Absent"]
        );
        Assert.Throws<InvalidDataException>(() => new GameCodeDeployment([missing]));
    }

    [Theory]
    [InlineData("Game.Code", "short")]
    public void CodeInputIdentityRejectsMalformedManifestData(
        string name,
        string fingerprint
    ) => Assert.Throws<InvalidDataException>(() => new GameCodeAssembly(name, fingerprint));

    private static GameCodeModule CreateModule(
        string name,
        string assembly,
        char fingerprint
    ) => new(name, AssemblyDomain.InnoScripting, [new GameCodeAssembly(assembly, new string(fingerprint, 64))], []);
}
