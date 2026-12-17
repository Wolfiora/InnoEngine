using System;
using System.IO;
using System.Threading.Tasks;
using Inno.Adapter.Content.FileSystem;
using Inno.Content;
using Inno.Testing.Content;

namespace Inno.Content.CacheProbe;

internal sealed class Program(
    string sourceDirectory,
    string cacheDirectory
) {
    private async Task<int> RunAsync()
    {
        using ContentTestStore source = ContentTestStore.FromDirectory(sourceDirectory);
        Console.WriteLine("ready");
        if (await Console.In.ReadLineAsync() != "prepare")
        {
            return 2;
        }
        var preparation = new FileContentPreparation(new FileContentCacheOptions(cacheDirectory));
        using FileContentStore store = await preparation.PrepareAsync(source);
        using ContentReadLease lease = store.Acquire(new ContentKey("pinned.bin"));
        using Stream reader = lease.OpenRead();
        string cache = Path.Combine(cacheDirectory, "Content", source.descriptor.contentHash);
        Console.WriteLine(File.ReadAllText(Path.Combine(cache, "current")));
        if (await Console.In.ReadLineAsync() != "release")
        {
            return 3;
        }
        var bytes = new byte[checked((int)lease.entry.length)];
        reader.ReadExactly(bytes);
        Console.WriteLine(Convert.ToHexString(bytes));
        return 0;
    }

    private static async Task<int> Main(string[] arguments)
    {
        try
        {
            return await new Program(arguments[0], arguments[1]).RunAsync();
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }
}
