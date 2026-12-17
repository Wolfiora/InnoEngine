using System;
using System.Collections.Generic;
using System.Reflection;

namespace Inno.Testing.Processes;

/// <summary>
/// Routes the declared native contracts of one test assembly to a separate main-thread host and executes them there.
/// </summary>
public abstract class NativeContractHost
{
    /// <summary>
    /// The contracts declared by this executable, keyed by their exact identifier.
    /// </summary>
    protected abstract IReadOnlyDictionary<string, Action> contracts { get; }

    /// <summary>
    /// Executes the single contract named by the process arguments on the calling thread.
    /// </summary>
    /// <param name="arguments">
    /// The process arguments; exactly one declared contract identifier.
    /// </param>
    /// <returns>
    /// Zero when the contract completed; one when it failed or the arguments name no declared contract.
    /// </returns>
    protected int Execute(string[] arguments)
    {
        try
        {
            if (arguments.Length != 1 || !contracts.TryGetValue(arguments[0], out Action? contract))
            {
                throw new ArgumentException("The native test host requires one declared contract.");
            }
            // Cocoa requires the process main thread, rather than an xUnit worker or a new managed thread.
            Console.Error.WriteLine($"Native contract started: {arguments[0]}; thread={Environment.CurrentManagedThreadId}.");
            contract();
            Console.Error.WriteLine($"Native contract completed: {arguments[0]}.");
            return 0;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }

    /// <summary>
    /// Runs a contract in a separate host when the current process cannot execute it on its main thread.
    /// </summary>
    /// <param name="assembly">
    /// The executable test assembly declaring the contract.
    /// </param>
    /// <param name="contract">
    /// The exact identifier of a declared contract.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the contract completed in a separate host; <see langword="false"/> when the caller
    /// must execute it in the current process.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// The separate host exceeded its execution budget.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The separate host failed, could not start, or did not drain its redirected output.
    /// </exception>
    protected static bool RunIfRequired(
        Assembly assembly,
        string contract
    ) {
        ArgumentNullException.ThrowIfNull(assembly);
        if (Assembly.GetEntryAssembly() == assembly)
        {
            return false;
        }
        if (!OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("INNO_TEST_MAIN_THREAD_HOST") != "1")
        {
            return false;
        }
        NativeProcessTestHost.Run(assembly.Location, contract);
        return true;
    }
}
