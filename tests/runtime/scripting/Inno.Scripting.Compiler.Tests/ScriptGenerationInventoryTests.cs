using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Xunit;

namespace Inno.Scripting.Compiler.Tests;

/// <summary>
/// Verifies that compilation returns the committed artifact bytes even after corruption of a generation cache hit.
/// </summary>
public sealed class ScriptGenerationInventoryTests
{
    [Fact]
    public void SameLengthSymbolCorruptionIsRepairedWithoutRecompiling()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Probe.cs", "public sealed class Probe { public int value { get; set; } }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        string output = Assert.IsType<string>(first.outputDirectory);
        string pdb = Assert.Single(first.artifactFingerprints.Keys.Where(static name => name == "Inno.GameScripts.pdb"));
        string path = Path.Combine(output, pdb);
        byte[] original = File.ReadAllBytes(path);
        string fingerprint = Convert.ToHexString(SHA256.HashData(original));
        Assert.Equal(fingerprint, first.artifactFingerprints[pdb]);
        byte[] corrupted = original.ToArray();
        corrupted[^1] ^= 1;
        File.WriteAllBytes(path, corrupted);

        ScriptCompilationResult repaired = fixture.Compile();

        Assert.True(repaired.success, string.Join(Environment.NewLine, repaired.diagnostics));
        Assert.Equal(output, repaired.outputDirectory);
        Assert.Empty(repaired.compiledAssemblyNames);
        Assert.Equal(fingerprint, repaired.artifactFingerprints[pdb]);
        Assert.Equal(original, File.ReadAllBytes(path));
    }
}
