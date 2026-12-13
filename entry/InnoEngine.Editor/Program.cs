using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Inno.Core.IO;
using Inno.Core.Jobs;
using Inno.Editor.Automation;
using Inno.Editor.Avalonia;
using Inno.Editor.ScriptExecution;
using Inno.Scripting.Compiler;
#if INNO_HOST_WINDOWS_X64
using Inno.Editor.WindowsX64;
#elif INNO_HOST_MACOS_ARM64
using Inno.Editor.MacOSArm64;
#endif

namespace InnoEngine.Editor;

internal sealed class Program
{
    private readonly EditorCliApplication m_editorCliApplication = new();

    private readonly FileLeaseSource m_leases = new();

    private int Run(string[] arguments)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (
            _,
            options
        ) =>
        {
            options.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            using IDisposable jobs = JobResourceManager.instance.EnterEntry(cancellation.Token);
            if (arguments is ["--help"] or ["-h"])
            {
                Console.Out.WriteLine("InnoEngine.Editor [project]");
                Console.Out.WriteLine("InnoEngine.Editor attach --session <id> (--stdio | --file <path> | --mcp)");
                Console.Out.WriteLine("InnoEngine.Editor sessions list");
                return 0;
            }
            if (arguments is ["attach", ..] or ["sessions", ..])
            {
                using var input = new StreamReader(Console.OpenStandardInput());
                using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return m_editorCliApplication.RunAsync(arguments, input, output, Console.Error, cancellation.Token)
                    .GetAwaiter()
                    .GetResult();
            }
            string ownership = ReadProductLock();
            // Product clean must wait until the running Editor has released its deployment.
            if (!File.Exists(ownership))
            {
                m_leases.AcquireAsync(ownership, TimeSpan.FromSeconds(10), cancellation.Token)
                    .GetAwaiter()
                    .GetResult()
                    .Dispose();
            }
            FileLease reading = m_leases.AcquireSharedAsync(ownership, TimeSpan.FromSeconds(10), cancellation.Token)
                .GetAwaiter()
                .GetResult();
            using (reading)
            {
                if (arguments is ["--script-compiler", string compilerDirectory])
                {
                    var worker = new ScriptCompilerWorker(compilerDirectory, static host => new AvaloniaScriptPresentationCompiler(host));
                    worker.RunAsync(cancellation.Token).GetAwaiter().GetResult();
                    return 0;
                }
                if (arguments is ["--script-authoring", string authoringDirectory])
                {
                    return new EditorAuthoringEntry().Run(authoringDirectory, cancellation.Token);
                }
                var execution = new EditorExecutionEntry();
                if (arguments is ["--script-execution-project", string project, EditorScriptExecution.WORKER_ARGUMENT])
                {
                    return execution.Run(project, cancellation.Token);
                }
                var projects = new EditorProjectLauncher(arguments);
#if INNO_HOST_WINDOWS_X64
                return new WindowsX64EditorComposition().Run(
                    arguments,
                    execution.launch,
                    projects.LaunchAsync,
                    cancellation.Token
                );
#elif INNO_HOST_MACOS_ARM64
                return new MacOSArm64EditorComposition().Run(
                    arguments,
                    execution.launch,
                    projects.LaunchAsync,
                    cancellation.Token
                );
#else
                throw new PlatformNotSupportedException("No Editor is implemented for this SDK host.");
#endif
            }
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private string ReadProductLock()
    {
        foreach (AssemblyMetadataAttribute metadata in typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (metadata.Key == "Inno.Editor.ProductLock" && !string.IsNullOrWhiteSpace(metadata.Value))
            {
                return metadata.Value;
            }
        }
        throw new InvalidOperationException("The Editor build did not declare its product ownership path.");
    }

    private static int Main(string[] arguments) => new Program().Run(arguments);
}
