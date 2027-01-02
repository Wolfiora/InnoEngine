using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using BGCS;
using BGCS.Core.Hosting;
using BGCS.Core.Plugins;
using BGCS.Core.Ports;
using BGCS.Frontend.Clang.Workers;
using BGCS.Hosting.Standard;

namespace Inno.Build.Bindings;

internal sealed class BindingHostFactory
{
    internal BindingHostBuilder CreateBuilder(
        NativeBindingProfile profile,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        string application = Path.GetDirectoryName(typeof(BindingHost).Assembly.Location)!;
        // MSBuild's application directory is not the privately loaded SDK's deployment root.
        BindingHostBuilder builder = BindingGenerator.CreateBuilder().ReplaceFactory<IFrontend>(
            "bgcs.frontend.clang.worker",
            new ExtensionDescriptor("inno.bindings.frontend.clang.worker", ExtensionPort.Frontend),
            context =>
            {
                HostServices host = context.RequireHostServices();
                var worker = new FrontendWorkerClient(
                    WorkerAssetLocator.Locate(host, applicationBase: application),
                    host,
                    TimeSpan.FromSeconds(300)
                );
                return new BindingFrontend(worker);
            }
        );
        profile.Configure(builder);
        return builder;
    }

    internal static HostServices CreateHostServices(string baseDirectory)
        => new HostServicesProvider().Create(new HostServicesRequest(baseDirectory, JsonSerializer.SerializeToElement(new { })));
}
