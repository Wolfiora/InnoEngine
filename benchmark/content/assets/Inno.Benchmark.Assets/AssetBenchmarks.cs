using System;
using System.IO;
using System.Linq;
using BenchmarkDotNet.Attributes;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Benchmark.AssetFixtures;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Assets;

/// <summary>
/// Measures asset lookup and in-memory cache behavior on an open authoring pipeline.
/// </summary>
/// <remarks>
/// BenchmarkDotNet derives a generated runner from this class, so it is not sealed.
/// </remarks>
[MemoryDiagnoser]
public class AssetBenchmarks
{
    private AssetWorkspace m_workspace = null!;
    private AssetPipeline m_pipeline = null!;
    private Guid[] m_ids = [];

    [Params(100, 1000)]
    public int assetCount;

    [GlobalSetup]
    public void Setup()
    {
        m_workspace = new AssetWorkspace(assetCount);
        m_pipeline = m_workspace.CreatePipeline();
        m_workspace.LoadAll(m_pipeline);
        m_ids = new Guid[assetCount];
        for (int index = 0; index < assetCount; index++)
        {
            if (!m_pipeline.TryGetInfo(m_workspace.paths[index], out AssetInfo? info) || info is null)
            {
                throw new InvalidDataException($"Missing asset {m_workspace.paths[index]}.");
            }
            m_ids[index] = info.persistentID;
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        m_pipeline.Dispose();
        m_workspace.Dispose();
    }

    [Benchmark(Description = "Lookup TryGetInfo(path) x N")]
    public int LookupByPath()
    {
        int found = 0;
        foreach (AssetPath path in m_workspace.paths)
        {
            found += m_pipeline.TryGetInfo(path, out _) ? 1 : 0;
        }
        return found;
    }

    [Benchmark(Description = "Load<T>(path) x N, memory cache hit")]
    public long LoadByPathHit() => m_workspace.LoadAll(m_pipeline);

    [Benchmark(Description = "Load<T>(guid) x N, memory cache hit")]
    public long LoadByIDHit()
    {
        long total = 0;
        foreach (Guid id in m_ids)
        {
            total += m_pipeline.Load<TextAsset>(id).content.Length;
        }
        return total;
    }

    [Benchmark(Description = "Rescan unchanged project")]
    public int Rescan()
    {
        m_pipeline.Rescan();
        return m_pipeline.GetFileSystemEntries(includeDirectories: false).Count;
    }

    internal static void MeasureProbe(ProbeReport report)
    {
        long baseline = ProbeReport.Settle();
        using (var workspace = new AssetWorkspace(1000))
        {
            AssetPipeline? pipeline = null;
            double cold;
            double hot;
            try
            {
                cold = ProbeReport.Time(() =>
                {
                    pipeline = workspace.CreatePipeline();
                    workspace.LoadAll(pipeline);
                });
                TextAsset firstAsset = pipeline!.Load<TextAsset>(workspace.paths[0]);
                TextAsset secondAsset = pipeline.Load<TextAsset>(workspace.paths[0]);
                report.Row("asset.1000.memory cache hit (same instance on reload)", ReferenceEquals(firstAsset, secondAsset) ? 1 : 0);
                long loaded = ProbeReport.Settle();
                firstAsset = null!;
                secondAsset = null!;
                int unloaded = pipeline.UnloadUnusedAssets();
                report.Row("asset.1000.UnloadUnusedAssets released", unloaded);
                report.Row("asset.1000.managed heap delta after unload KiB", (ProbeReport.Settle() - loaded) / 1024.0);
                double reload = ProbeReport.Time(() => workspace.LoadAll(pipeline));
                report.Row("asset.1000.reload after unload (artifact hit) ms", reload);
                hot = ProbeReport.Median(() => workspace.LoadAll(pipeline));
            }
            finally
            {
                pipeline?.Dispose();
            }

            double warm = ProbeReport.Time(() =>
            {
                using AssetPipeline next = workspace.CreatePipeline();
                workspace.LoadAll(next);
            });
            int artifacts = Directory.Exists(workspace.libraryRoot)
                            ? Directory.EnumerateFiles(workspace.libraryRoot, "*", SearchOption.AllDirectories).Count()
                            : 0;
            string export = Path.Combine(workspace.root, "Export");
            double exportMs = 0;
            using (AssetPipeline exporter = workspace.CreatePipeline())
            {
                workspace.LoadAll(exporter);
                exportMs = ProbeReport.Time(() => exporter.ExportRuntimeArtifacts(export));
            }
            long exportBytes = Directory
                .EnumerateFiles(export, "*", SearchOption.AllDirectories)
                .Sum(static path => new FileInfo(path).Length);
            report.Row("asset.1000.first open+load, empty Library (cold import) ms", cold);
            report.Row("asset.1000.memory hit load-all median ms", hot);
            report.Row("asset.1000.new pipeline+load, populated Library (warm) ms", warm);
            report.Row("asset.1000.Library files", artifacts);
            report.Row("packaging.1000.ExportRuntimeArtifacts ms", exportMs);
            report.Row("packaging.1000.exported KiB", exportBytes / 1024.0);
        }
        report.Row("asset.retained after dispose KiB", (ProbeReport.Settle() - baseline) / 1024.0);
    }
}
