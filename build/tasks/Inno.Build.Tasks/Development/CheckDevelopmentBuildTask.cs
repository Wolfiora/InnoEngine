using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Build.Framework;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Core.IO;

using BuildTask = Microsoft.Build.Utilities.Task;

namespace Inno.Build.Tasks;

/// <summary>
/// Checks a development entry before SDK reference traversal and records only successful, stable builds.
/// </summary>
public sealed class CheckDevelopmentBuildTask : BuildTask, ICancelableTask
{
    private readonly StandardBuildEnvironment m_environment = new();
    private readonly CancellationTokenSource m_cancellation = new();
    private bool m_finished;

    /// <summary>
    /// Gets or sets the absolute source checkout.
    /// </summary>
    [Required]
    public string EngineRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the selected development target.
    /// </summary>
    [Required]
    public string TargetId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the matching Native product.
    /// </summary>
    [Required]
    public string ProductId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the selected SDK tools directory.
    /// </summary>
    [Required]
    public string SdkDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the restored entry assets.
    /// </summary>
    [Required]
    public string Assets { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the intermediate file reserved by this entry.
    /// </summary>
    [Required]
    public string Receipt { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the managed entry assembly to verify.
    /// </summary>
    [Required]
    public string AssemblyPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the existing development product lease location.
    /// </summary>
    [Required]
    public string ProductLock { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the effective SDK request properties.
    /// </summary>
    public string[] Request { get; set; } = [];

    /// <summary>
    /// Gets or sets the reviewed environment dependencies of non-SDK tasks.
    /// </summary>
    public ITaskItem[] TaskInputs { get; set; } = [];

    /// <summary>
    /// Gets or sets whether this invocation can reuse a verified Debug deployment.
    /// </summary>
    public bool AllowReuse { get; set; }

    /// <summary>
    /// Gets or sets whether a completed build may publish evidence.
    /// </summary>
    public bool Complete { get; set; }

    /// <summary>
    /// Gets or sets the complete input identity captured before the build.
    /// </summary>
    [Output]
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>
    /// Gets whether the owned restore graph remains valid independently of Native preparation.
    /// </summary>
    [Output]
    public bool RestoreCurrent { get; private set; }

    /// <summary>
    /// Gets or sets the product-owned binding selection.
    /// </summary>
    [Output]
    public string Selection { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the product-owned offline tools.
    /// </summary>
    [Output]
    public string Tools { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the product deployment used by managed references.
    /// </summary>
    [Output]
    public string Deployment { get; set; } = string.Empty;

    /// <summary>
    /// Gets whether all input and output evidence is current.
    /// </summary>
    [Output]
    public bool Current { get; private set; }

    /// <summary>
    /// Cancels the current check.
    /// </summary>
    public void Cancel()
    {
        lock (m_cancellation)
        {
            if (!m_finished)
            {
                m_cancellation.Cancel();
            }
        }
    }

    /// <summary>
    /// Verifies the selected product, declining reuse when the evidence is incomplete.
    /// </summary>
    /// <returns>
    /// False if cancellation or an ownership failure prevents a safe build.
    /// </returns>
    public override bool Execute()
    {
        try
        {
            CancellationToken cancellationToken = m_cancellation.Token;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(EngineRoot));
            var paths = new PathBoundary();
            paths.RequireUnlinkedPath(root, Receipt);
            paths.RequireUnlinkedPath(root, AssemblyPath);
            paths.RequireUnlinkedPath(root, ProductLock);
            string declaration = Path.ChangeExtension(AssemblyPath, ".product");
            paths.RequireUnlinkedPath(root, declaration);
            if (Path.GetFileName(Receipt) != "development.receipt" || Path.GetFileName(ProductLock) != "product.lock")
            {
                throw new InvalidDataException("Unexpected development build ownership.");
            }
            paths.RequireUnlinkedPath(root, Path.ChangeExtension(ProductLock, ".build.lock"));
            IBuildEngine4 engine = (IBuildEngine4)BuildEngine;
            if (Complete)
            {
                DevelopmentBuildLease.RequireWriter(engine, ProductLock);
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(AssemblyPath))
                {
                    throw new FileNotFoundException("The completed Editor build did not produce its assembly.", AssemblyPath);
                }
                new AtomicFile().WriteAllBytes(declaration, Encoding.UTF8.GetBytes(ProductLock), true, cancellationToken);
                try
                {
                    if (AllowReuse && Fingerprint.Length != 0)
                    {
                        TryCheck(root, cancellationToken);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch
                {
                    File.Delete(declaration);
                    File.Delete(Receipt);
                    throw;
                }
                return true;
            }
            DevelopmentBuildLease lease = DevelopmentBuildLease.Begin(engine, ProductLock, cancellationToken);
            Log.LogMessage(MessageImportance.Normal, "INNO-DEVELOPMENT acquired build ownership");
            if (AllowReuse)
            {
                using FileLease reading = lease.Read(cancellationToken);
                TryCheck(root, cancellationToken);
                if (Current)
                {
                    return true;
                }
            }
            lease.BeginWrite(cancellationToken);
            // Clean may have completed during the transition from shared to exclusive access.
            if (RestoreCurrent && !File.Exists(Receipt))
            {
                RestoreCurrent = false;
                Selection = string.Empty;
                Tools = string.Empty;
                Deployment = string.Empty;
            }
            if (File.Exists(declaration))
            {
                File.Delete(declaration);
            }
            if (File.Exists(Receipt))
            {
                File.Delete(Receipt);
            }
            return true;
        }
        catch (Exception error)
        {
            Log.LogErrorFromException(error, showStackTrace: true);
            return false;
        }
        finally
        {
            lock (m_cancellation)
            {
                m_finished = true;
                m_cancellation.Dispose();
            }
        }
    }

    private void TryCheck(
        string root,
        CancellationToken cancellationToken
    ) {
        try
        {
            Check(root, cancellationToken);
        }
        catch (Exception error) when (error.GetBaseException() is IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException or System.Xml.XmlException or NotSupportedException or AggregateException
            or KeyNotFoundException
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT unavailable: {0}", error.GetBaseException().GetType().Name);
        }
    }

    private void Check(
        string root,
        CancellationToken cancellationToken
    ) {
        BuildCompositionContext execution = m_environment.Capture(AppContext.BaseDirectory, new BuildTargetID(TargetId));
        BuildDistribution distribution = StandardBuildDistribution.Create(execution).build;
        INativeToolchainProvider provider = distribution.ResolveNativeToolchain(TargetId);
        var revisions = new FileRevisionReader(root);
        if (!revisions.hasJournal)
        {
            Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT no file revision journal");
            return;
        }
        var context = new NativeBuildContext(root, "debug");
        context = context.WithToolchain(
            provider.ResolveAsync(context, execution.host, TargetId, cancellationToken).AsTask().GetAwaiter().GetResult()
        );
        var inputs = new DevelopmentBuildInputs(revisions, root);
        inputs.AddProject(SdkDirectory, Assets, TargetId, AssemblyPath, ProductId);
        inputs.AddNative(context, distribution.ResolveNativeProduct(TargetId, ProductId).plan, cancellationToken);
        var properties = new ManagedBuildProperties(SdkDirectory);
        foreach (ITaskItem task in TaskInputs)
        {
            properties.Declare(task.GetMetadata("FullPath"), task.GetMetadata("TaskName"), task.GetMetadata("Environment"));
        }
        DevelopmentBuildIdentity identity = inputs.Capture(
            properties,
            Request,
            ((IBuildEngine6)BuildEngine).GetGlobalProperties(),
            cancellationToken
        );
        string fingerprint = identity.Fingerprint();
        string output = Path.GetDirectoryName(AssemblyPath)!;
        if (Complete)
        {
            if (fingerprint == Fingerprint && File.Exists(AssemblyPath)
                && Selection.Length != 0 && Tools.Length != 0 && Deployment.Length != 0
            ) {
                var receipt = new DevelopmentBuildReceipt(identity, string.Empty, Selection, Tools, Deployment);
                string outputs = receipt.CaptureOutputs(revisions, root, output, cancellationToken);
                (receipt with { outputs = outputs }).Write(Receipt, cancellationToken);
                Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT recorded {0}", fingerprint);
            }
            else
            {
                Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT unstable inputs or incomplete product");
            }
            return;
        }
        Fingerprint = fingerprint;
        DevelopmentBuildReceipt? previous = DevelopmentBuildReceipt.Read(Receipt);
        if (previous is null)
        {
            Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT full: missing or invalid receipt");
            return;
        }
        DevelopmentBuildIdentity recorded = previous.inputs;
        if (identity != recorded)
        {
            Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT changed: {0}", string.Join(", ", identity.Changes(recorded)));
        }
        if (identity.project != recorded.project || identity.request != recorded.request
            || identity.globals != recorded.globals || identity.environment != recorded.environment
        ) {
            return;
        }
        if (!File.Exists(AssemblyPath) || previous.outputs != previous.CaptureOutputs(revisions, root, output, cancellationToken))
        {
            Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT changed outputs");
            return;
        }
        RestoreCurrent = true;
        if (identity.native != recorded.native)
        {
            return;
        }
        Selection = previous.selection;
        Tools = previous.tools;
        Deployment = previous.deployment;
        Current = identity.source == recorded.source;
        Log.LogMessage(MessageImportance.High, "INNO-DEVELOPMENT {0}", Current ? "current" : "source changes");
    }
}
