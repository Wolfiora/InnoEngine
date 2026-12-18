using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Build.Framework;

using BuildTask = Microsoft.Build.Utilities.Task;

namespace Inno.Build.TaskHosting;

/// <summary>
/// Claims private publisher storage before copying any task assembly into the load directory.
/// </summary>
public sealed class TaskRuntimeBootstrapOwner : BuildTask
{
    /// <summary>
    /// Gets or sets the absolute publisher root managed by the standard distribution.
    /// </summary>
    [Required]
    public string Root { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the current publisher load identity.
    /// </summary>
    [Required]
    public string Identity { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the freshly built Foundation assembly selected by this SDK bootstrap.
    /// </summary>
    [Required]
    public string FoundationAssembly { get; set; } = string.Empty;

    /// <summary>
    /// Gets the new process-owned directory whose claim precedes all bootstrap payloads.
    /// </summary>
    [Output]
    public string Directory { get; private set; } = string.Empty;

    /// <summary>
    /// Establishes ownership through Core.IO; no SDK object or lease enters the Build registry.
    /// </summary>
    /// <returns>
    /// True after a successful claim, or false with an error before the publisher is copied.
    /// </returns>
    public override bool Execute()
    {
        try
        {
            // The SDK inline compiler targets netstandard. Invoke only the public Foundation
            // entry so its current runtime contract does not become a duplicate bootstrap writer.
            // The IDE build host must not keep the normal SDK output file locked between builds.
            Assembly foundation = Assembly.Load(File.ReadAllBytes(FoundationAssembly));
            Type owner = foundation.GetType("Inno.Core.IO.ProcessOwnedDirectory", throwOnError: true)!;
            MethodInfo create = owner.GetMethod(
                "CreateForProcessAsync",
                BindingFlags.Public | BindingFlags.Static,
                null,
                [typeof(string), typeof(string), typeof(CancellationToken)],
                null
            )!;
            object pending = create.Invoke(null, [Root, Identity, CancellationToken.None])!;
            Task<string> operation = (Task<string>)pending
                .GetType()
                .GetMethod("AsTask", BindingFlags.Public | BindingFlags.Instance)!
                .Invoke(pending, null)!;
            Directory = operation.GetAwaiter().GetResult();
            return true;
        }
        catch (Exception failure)
        {
            Log.LogErrorFromException(failure, showStackTrace: true);
            return false;
        }
    }
}
