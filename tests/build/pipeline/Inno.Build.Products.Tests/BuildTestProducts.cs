using System;
using System.IO;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.WindowsX64;

namespace Inno.Build.Products.Tests;

internal sealed class BuildTestProducts
{
    private readonly BuildDistribution m_distribution = Distribution();

    internal ProductNativeBuildPlan Player() => m_distribution.ResolveNativeProduct("windows-x64", "player").plan;

    internal ProductNativeBuildPlan Editor() => m_distribution.ResolveNativeProduct("windows-x64", "editor").plan;

    internal ProductNativeBuildPlan StaticPlayer() => m_distribution.ResolveNativeProduct("browser-wasm", "player").plan;

    internal static BuildHostDescriptor WindowsHost()
        => new WindowsBuildHostProvider().TryCapture()
           ?? throw new PlatformNotSupportedException("This native fixture requires a Windows build host.");

    internal static BuildDistribution Distribution()
        => StandardBuildDistribution.Create(
            new BuildCompositionContext(
                "explicit-sdk",
                Path.GetTempPath(),
                new BuildHostDescriptor("Windows", "x64"),
                new BuildTargetID("windows-x64")
            )
        ).build;
}
