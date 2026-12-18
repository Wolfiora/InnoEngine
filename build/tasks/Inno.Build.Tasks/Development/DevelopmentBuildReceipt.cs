using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Xml.Linq;
using Inno.Core.IO;

namespace Inno.Build.Tasks;

internal sealed record DevelopmentBuildReceipt(
    DevelopmentBuildIdentity inputs,
    string outputs,
    string selection,
    string tools,
    string deployment
) {
    internal void Write(
        string path,
        CancellationToken cancellationToken
    ) {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(this);
        new AtomicFile().WriteAllBytes(path, [..SHA256.HashData(payload), ..payload], true, cancellationToken);
    }

    internal string CaptureOutputs(
        FileRevisionReader revisions,
        string root,
        string output,
        CancellationToken cancellationToken
    ) {
        var files = new DevelopmentFileSet(revisions, root);
        var paths = new PathBoundary();
        paths.RequireUnlinkedPath(root, selection);
        paths.RequireUnlinkedPath(Path.Combine(root, "artifacts", "native"), tools);
        paths.RequireUnlinkedPath(root, deployment);
        files.Include(deployment);
        files.Include(output);
        files.Add(selection);
        files.Include(tools);
        foreach (XElement artifact in XDocument.Load(selection).Descendants("BindGenArtifactDirectory"))
        {
            paths.RequireUnlinkedPath(Path.Combine(root, "artifacts", "bindings"), artifact.Value);
            files.Include(artifact.Value);
        }
        return files.Capture(cancellationToken);
    }

    internal static DevelopmentBuildReceipt? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        byte[] bytes = File.ReadAllBytes(path);
        int offset = SHA256.HashSizeInBytes;
        if (bytes.Length <= offset || !SHA256.HashData(bytes.AsSpan(offset)).AsSpan().SequenceEqual(bytes.AsSpan(0, offset)))
        {
            return null;
        }
        DevelopmentBuildReceipt? receipt = JsonSerializer.Deserialize<DevelopmentBuildReceipt>(bytes.AsSpan(offset));
        return receipt is { inputs: not null, outputs.Length: > 0, selection.Length: > 0, tools.Length: > 0, deployment.Length: > 0 }
               ? receipt
               : null;
    }
}
