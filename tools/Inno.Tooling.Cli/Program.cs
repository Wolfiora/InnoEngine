using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;
using Inno.Tooling.Architecture;
using Inno.Tooling.Validation;

namespace Inno.Tooling.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        var gate = new Lock();
        using var cancellation = new CancellationTokenSource();
        Task? cancellationTask = null;
        Console.CancelKeyPress += Cancel;
        try
        {
            using IDisposable jobs = JobResourceManager.instance.EnterEntry(cancellation.Token);
            return arguments switch
            {
                ["validate", .. var options] => await ValidationCommand.ExecuteAsync(options, cancellation.Token).ConfigureAwait(false),
                ["docs", .. var options] => await DocumentationReferences.ExecuteAsync(options, cancellation.Token).ConfigureAwait(false),
                ["rules", "select", .. var options] => RepositoryRuleSelection.Execute(options),
                _ => throw new ArgumentException("Expected validate, docs or rules select.")
            };
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
            Task callbacks;
            lock (gate)
            {
                // A console callback already queued at unsubscription must not touch a disposed token source.
                callbacks = cancellationTask ??= Task.CompletedTask;
            }
            await callbacks.ConfigureAwait(false);
        }

        void Cancel(
            object? sender,
            ConsoleCancelEventArgs options
        ) {
            options.Cancel = true;
            lock (gate)
            {
                cancellationTask ??= cancellation.CancelAsync();
            }
        }
    }
}
