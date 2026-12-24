using System.Diagnostics;

namespace DupleXMail.Tests;

/// <summary>Drives the real window through both paths. Runs only when DXM_WINDOW names the app and DXM_SHOTS a folder.</summary>
public class WindowTest
{
    [Fact]
    public async Task Walkthrough()
    {
        if (Environment.GetEnvironmentVariable("DXM_WINDOW") is not { } exe || Environment.GetEnvironmentVariable("DXM_SHOTS") is not { } dir) return;
        using var imap = new FakeImap { SlowOutsideOutlook = 200 }; imap.RefuseSubjects.Add("Sample message 17");
        var p = Process.Start(new ProcessStartInfo(exe, ["--shots", dir]) { Environment = { ["DXM_TEST_IMAP"] = imap.Port.ToString() } })!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        try { await p.WaitForExitAsync(limit.Token); } finally { if (!p.HasExited) p.Kill(); }
        var log = File.ReadAllText(Path.Combine(dir, "log.txt")) + string.Join("\n", imap.Boxes.Select(b => $"{b.Key}: {b.Value.Count}"));
        File.WriteAllText(Path.Combine(dir, "log.txt"), log);
        Assert.DoesNotContain("TIMEOUT", log); Assert.DoesNotContain("Exception", log);
        Assert.Contains("password file after finishing: false", log, StringComparison.OrdinalIgnoreCase);
    }
}
