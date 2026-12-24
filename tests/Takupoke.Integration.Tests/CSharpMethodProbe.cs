using System.Diagnostics;
using Xunit;

namespace Takupoke.Integration.Tests;

// Compile actual UI method bodies against narrowly controlled native boundaries.
// The probe has no NuGet packages, network feeds, or application data directory.
internal static class CSharpMethodProbe
{
    // The first compilation on a busy two-core Windows machine alone takes close to a minute.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);
    internal static async Task AssertRunAsync(string program)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-ui-method-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Probe.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NoWarn>CS0067;CS0169;CS0649</NoWarn></PropertyGroup></Project>");
            await File.WriteAllTextAsync(Path.Combine(root, "NuGet.Config"), "<configuration><packageSources><clear /></packageSources></configuration>");
            await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), program);
            await File.WriteAllTextAsync(Path.Combine(root, "Words.cs"), "global using static Words;\ninternal static class Words { public static string Tr(string text) => text; public static string Trf(FormattableString text) => text.ToString(); }");
            var build = await Run(root, "build", "Probe.csproj", "--configuration", "Release", "--disable-build-servers", "--nologo", "--verbosity", "quiet");
            Assert.True(build.Code == 0, build.Output);
            var run = await Run(root, Path.Combine(root, "bin", "Release", "net10.0", "Probe.dll"));
            Assert.True(run.Code == 0, run.Output);
        }
        finally { await DeleteAsync(root); }
    }
    /// <summary>Windows releases the files of a stopped process a moment later, and that must not replace the result of the test.</summary>
    private static async Task DeleteAsync(string root)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try { Directory.Delete(root, true); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
        }
        Console.Error.WriteLine("A temporary probe directory is still in use and was left behind.");
    }
    private static async Task<(int Code, string Output)> Run(string root, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var value in args) start.ArgumentList.Add(value);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(Limit); }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        return (process.ExitCode, await output + await error);
    }
}
