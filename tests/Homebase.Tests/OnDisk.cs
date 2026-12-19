using System.Text;

namespace Homebase.Tests;

/// <summary>What's really written on the disk, for a test of what must never be there as it is.</summary>
internal static class OnDisk
{
    /// <summary>
    /// All that's in these files together, read while the host goes on using them. SQLite takes a database's journal away
    /// when the last to have it open closes it, once what it held is in the database, which may have been read by then. So
    /// when one has gone since they were listed, or is locked just then, they're all listed and read again.
    /// </summary>
    public static async Task<string> ReadAsync(Func<IEnumerable<string>> list)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var held = new StringBuilder();
                foreach (var file in list().ToList())
                {
                    await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var read = new MemoryStream();
                    await stream.CopyToAsync(read);
                    held.AppendLine(Encoding.UTF8.GetString(read.ToArray()));
                }
                return held.ToString();
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(20);
            }
        }
    }
}
