using Xunit;
using Takupoke.Win.Platform;

namespace Takupoke.Integration.Tests;

public sealed class ProbeFileTests
{
    [Fact]
    public async Task ReplacesAFileThatTheOtherProcessIsReading()
    {
        var directory = Directory.CreateTempSubdirectory("takupoke-probe-");
        try
        {
            var path = Path.Combine(directory.FullName, "count.txt");
            ProbeFile.Write(path, "1");
            Task write;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (OperatingSystem.IsWindows())
                {
                    // The reason for waiting: a plain replacement fails although the reader shares everything.
                    File.WriteAllText(path + ".plain", "2");
                    Assert.Throws<UnauthorizedAccessException>(() => File.Move(path + ".plain", path, true));
                }
                write = Task.Run(() => ProbeFile.Write(path, "2"));
                await Task.Delay(100);
                if (OperatingSystem.IsWindows()) Assert.False(write.IsCompleted);
            }
            await write.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("2", ProbeFile.Read(path));
        }
        finally { directory.Delete(true); }
    }
}
