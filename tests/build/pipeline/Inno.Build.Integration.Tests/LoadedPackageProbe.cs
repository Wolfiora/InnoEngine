using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using BGCS.Runtime;
using Xunit;
using Xunit.Sdk;

namespace Inno.Build.Integration.Tests;

internal sealed class LoadedPackageProbe(string expectedPath)
{
    internal const string VERIFIED = "loaded-content-mismatch-rejected;context-collected;assembly-collected";

    internal static void AssertLoadedContent(
        string expected,
        Assembly loaded
    ) => Assert.Equal(
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(expected))),
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(loaded.Location)))
    );

    [MethodImpl(MethodImplOptions.NoInlining)]
    private (WeakReference context, WeakReference assembly) LoadMismatchedContent(
        string mismatch,
        Assembly loaded
    ) {
        var context = new AssemblyLoadContext("package-content-mismatch", isCollectible: true);
        try
        {
            Assembly different = context.LoadFromAssemblyPath(mismatch);
            Assert.Equal(loaded.GetName().FullName, different.GetName().FullName);
            Assert.Equal(loaded.ManifestModule.ModuleVersionId, different.ManifestModule.ModuleVersionId);
            Assert.Throws<EqualException>(() => AssertLoadedContent(expectedPath, different));
            return (new WeakReference(context), new WeakReference(different));
        }
        finally
        {
            context.Unload();
        }
    }

    private static void Main(string[] args)
    {
        if (args.Length != 2)
        {
            throw new ArgumentException("Expected the restored assembly path and the mismatched assembly path.");
        }
        (WeakReference retired, WeakReference retiredAssembly) = new LoadedPackageProbe(args[0]).LoadMismatchedContent(
            args[1],
            typeof(Utf8Codec).Assembly
        );
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(retired.IsAlive);
        Assert.False(retiredAssembly.IsAlive);
        Console.WriteLine(VERIFIED);
    }
}
