using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;

namespace Inno.Build.Integration.Tests;

public sealed class DotNetSdkEnvironmentTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly DotNetSdkResolver m_dotNetSdkResolver = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    [Fact]
    public async Task SelectedSdkIgnoresAnInvokingBuildsSdkIdentityAndPreservesItsNativeEnvironment()
    {
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? m_toolchainEnvironment.ResolveExecutable("dotnet");
        string? parent = Environment.GetEnvironmentVariable("MSBuildSDKsPath");
        var inherited = new Dictionary<string, string>
        {
            ["MSBuildSDKsPath"] = "not-an-installed-sdk",
            ["MSBUILD_EXE_PATH"] = "not-a-loaded-msbuild",
            ["DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR"] = "not-a-resolver-sdk",
            ["INNO_SELECTED_NATIVE_SDK"] = "explicit-native-sdk"
        };
        IReadOnlyDictionary<string, string?> selected = m_dotNetSdkEnvironment.Create(host, inherited);
        Assert.Null(selected["MSBuildSDKsPath"]);
        Assert.Null(selected["MSBUILD_EXE_PATH"]);
        Assert.Equal("explicit-native-sdk", selected["INNO_SELECTED_NATIVE_SDK"]);
        Assert.Equal("not-an-installed-sdk", inherited["MSBuildSDKsPath"]);
        string root = Path.Combine(Path.GetTempPath(), "InnoManagedSdk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string project = Path.Combine(root, "Sdk.csproj");
            await File.WriteAllTextAsync(
                project,
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
            );
            string output = await m_toolchainEnvironment.CaptureOutputAsync(
                host,
                ["msbuild", project, "-nologo", "-nodeReuse:false", "-getProperty:TargetFramework"],
                root,
                selected,
                CancellationToken.None
            );
            Assert.Equal("net10.0", output.Trim());
            string resolvedHost = m_toolchainEnvironment.ResolveExecutable(host);
            string relativeHost = Path.GetRelativePath(Environment.CurrentDirectory, resolvedHost);
            DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveAsync(relativeHost, project);
            Assert.Equal(resolvedHost, sdk.hostPath);
            string sdkVersion = await m_toolchainEnvironment.CaptureOutputAsync(
                sdk.hostPath,
                [sdk.cliPath, "--version"],
                root,
                m_dotNetSdkEnvironment.Create(sdk.hostPath),
                CancellationToken.None
            );
            Assert.Equal(sdk.sdkIdentity, sdkVersion.Trim());
            Assert.Equal(parent, Environment.GetEnvironmentVariable("MSBuildSDKsPath"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
