using System;
using System.IO;
using System.Threading.Tasks;
using Inno.Adapter.Content.FileSystem;
using Inno.Content;
using Inno.Testing.Content;

internal sealed class Program
{
    private Program() {}

    private static async Task<int> Main(string[] arguments)
    {
        try
        {
            using ContentTestStore source = ContentTestStore.FromDirectory(arguments[0]);
            Console.WriteLine("ready");
            if (await Console.In.ReadLineAsync() != "prepare")
            {
                return 2;
            }
            var preparation = new FileContentPreparation(new FileContentCacheOptions(arguments[1]));
            using FileContentStore store = await preparation.PrepareAsync(source);
            using ContentReadLease lease = store.Acquire(new ContentKey("pinned.bin"));
            using Stream reader = lease.OpenRead();
            string cache = Path.Combine(arguments[1], "Content", source.descriptor.contentHash);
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
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }
}
