using System.Diagnostics;
using System.IO;

namespace Takupoke.Win.Platform;

/// <summary>The small files through which the offline test network and the UI tests, two processes, tell each other their state.</summary>
internal static class ProbeFile
{
    private static readonly TimeSpan ReaderLimit = TimeSpan.FromSeconds(2);
    internal static string Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var text = new StreamReader(file); return text.ReadToEnd();
    }
    /// <summary>Replaces the file whole. Windows refuses that while the other process has it open, which lasts only for one short read.</summary>
    internal static void Write(string path, string value)
    {
        File.WriteAllText(path + ".tmp", value);
        for (var waited = Stopwatch.StartNew(); ; Thread.Sleep(5))
        {
            try { File.Move(path + ".tmp", path, true); return; }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException && waited.Elapsed < ReaderLimit) { }
        }
    }
}
