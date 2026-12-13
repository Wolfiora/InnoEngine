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

internal sealed class LoadedPackageProbe
{
    internal const string VERIFIED = "loaded-content-mismatch-rejected;context-collected;assembly-collected";

    private LoadedPackageProbe() {}

    internal static void AssertLoadedContent(
        string expected,
        Assembly loaded
    ) => Assert.Equal(
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(expected))),
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(loaded.Location)))
    );

    private static void Main(string[] args)
    {
        if (args.Length != 2)
        {
            throw new ArgumentException("Expected the restored assembly path and the mismatched assembly path.");
        }
        (WeakReference retired, WeakReference retiredAssembly) = LoadMismatchedContent(args[0], args[1], typeof(Utf8Codec).Assembly);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(retired.IsAlive);
        Assert.False(retiredAssembly.IsAlive);
        Console.WriteLine(VERIFIED);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference context, WeakReference assembly) LoadMismatchedContent(
        string expected,
        string mismatch,
        Assembly loaded
    ) {
        var context = new AssemblyLoadContext("package-content-mismatch", isCollectible: true);
        try
        {
            Assembly different = context.LoadFromAssemblyPath(mismatch);
            Assert.Equal(loaded.GetName().FullName, different.GetName().FullName);
            Assert.Equal(loaded.ManifestModule.ModuleVersionId, different.ManifestModule.ModuleVersionId);
            Assert.Throws<EqualException>(() => AssertLoadedContent(expected, different));
            return (new WeakReference(context), new WeakReference(different));
        }
        finally
        {
            context.Unload();
        }
    }
}
