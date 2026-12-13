using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.MacOSArm64;

/// <summary>
/// Resolves the MacOS SDK for a declared target without deriving publication policy from this process.
/// </summary>
public sealed class MacOSArm64NativeToolchainProvider : INativeToolchainProvider
{
    private readonly NativeToolchainPreparation m_nativeToolchainPreparation = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly MacOSArm64LinkerSettings m_linker = new();
    private readonly string m_dotnetHost;

    /// <summary>
    /// Captures the explicit managed executable used by Native binding generation.
    /// </summary>
    /// <param name="dotnetHost">
    /// The explicitly selected SDK executable path or command.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The host command is empty.
    /// </exception>
    public MacOSArm64NativeToolchainProvider(string dotnetHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetHost);
        m_dotnetHost = dotnetHost;
    }

    /// <inheritdoc/>
    public async ValueTask<NativeToolchainSelection> ResolveAsync(
        NativeBuildContext context,
        BuildHostDescriptor host,
        string targetID,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(host);
        cancellationToken.ThrowIfCancellationRequested();
        if (!(host.system == "MacOS" && host.architecture == "arm64" && targetID == "macos-arm64"))
        {
            throw new PlatformNotSupportedException($"The MacOS SDK cannot build '{targetID}' on {host.system}/{host.architecture}.");
        }
        var tools = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dotnet"] = m_toolchainEnvironment.ResolveExecutable(m_dotnetHost)
        };
        Dictionary<string, string> environment = m_nativeToolchainPreparation.CreateEnvironment();
        List<string> inputs = [];
        List<string> cmakeArguments = [];
        string xcrun = m_toolchainEnvironment.ResolveExecutable("xcrun");
        tools["clang"] = (await m_toolchainEnvironment.CaptureOutputAsync(
            xcrun,
            ["--find", "clang"],
            context.engineRoot,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false)).Trim();
        tools["clang++"] = (await m_toolchainEnvironment.CaptureOutputAsync(
            xcrun,
            ["--find", "clang++"],
            context.engineRoot,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false)).Trim();
        string sdk = (await m_toolchainEnvironment.CaptureOutputAsync(
            xcrun,
            ["--sdk", "macosx", "--show-sdk-path"],
            context.engineRoot,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false)).Trim();
        environment["SDKROOT"] = sdk;
        inputs.AddRange([xcrun, Path.Combine(sdk, "usr", "include"), Path.Combine(sdk, "usr", "lib")]);
        cmakeArguments.AddRange(["-DCMAKE_OSX_SYSROOT=" + sdk, "-DCMAKE_OSX_ARCHITECTURES=arm64"]);
        ConfigureTools(tools, environment, cmakeArguments);

        return m_nativeToolchainPreparation.Freeze(
            targetID,
            host,
            tools,
            environment,
            inputs,
            cmakeArguments,
            m_linker.Create(),
            false,
            new NativeCompilerInputs(tools["clang"], tools["clang++"], sdk)
        );
    }

    private void ConfigureTools(
        Dictionary<string, string> tools,
        Dictionary<string, string> environment,
        List<string> cmakeArguments
    ) {
        var toolchainEnvironment = new ToolchainEnvironment();
        tools["make"] = toolchainEnvironment.ResolveExecutable("make");
        tools["cmake"] = toolchainEnvironment.ResolveExecutable("cmake");
        environment["CC"] = tools["clang"];
        environment["CXX"] = tools["clang++"];
        cmakeArguments.AddRange([
            "-DCMAKE_C_COMPILER=" + environment["CC"],
            "-DCMAKE_CXX_COMPILER=" + environment["CXX"]
        ]);
    }
}
