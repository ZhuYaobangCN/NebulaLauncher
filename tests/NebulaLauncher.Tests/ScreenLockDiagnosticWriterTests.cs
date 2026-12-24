using System.Diagnostics;
using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Infrastructure.Windows.Diagnostics;

namespace NebulaLauncher.Tests;

public sealed class ScreenLockDiagnosticWriterTests
{
    [Fact]
    public void RecordsLifecycleAndRuntimeIdentityWithoutOtherConfiguration()
    {
        var root = Root();
        using (var writer = new ScreenLockDiagnosticWriter(root, "Debug fixture build", "C:\\fixture\\NebulaLauncher.exe"))
        {
            Assert.Equal(Path.Combine(root, "logs"), writer.LogDirectory);
            writer.Record("input-abort", "system-lock", 12, true, 0);
        }

        var entries = Entries(root);
        Assert.Equal(new[] { "process-start", "input-abort", "process-stop" }, entries.Select(entry => entry.GetProperty("event").GetString()));
        var entry = entries[1];
        Assert.Equal("Debug fixture build", entry.GetProperty("buildIdentity").GetString());
        Assert.Equal("C:\\fixture\\NebulaLauncher.exe", entry.GetProperty("executablePath").GetString());
        Assert.Equal(Environment.ProcessId, entry.GetProperty("pid").GetInt32());
        Assert.True(entry.GetProperty("threadId").GetInt32() > 0);
        Assert.Equal(12, entry.GetProperty("generation").GetInt64());
        Assert.True(entry.GetProperty("success").GetBoolean());
        Assert.Equal(0, entry.GetProperty("error").GetInt32());
        Assert.Equal("system-lock", entry.GetProperty("reason").GetString());
        Assert.EndsWith("Z", entry.GetProperty("timestampUtc").GetString());
        Assert.True(entry.GetProperty("elapsedMilliseconds").GetDouble() >= 0);
        Assert.True(entries[0].GetProperty("elapsedMilliseconds").GetDouble() <= entries[^1].GetProperty("elapsedMilliseconds").GetDouble());
        Assert.DoesNotContain("arguments", entry.EnumerateObject().Select(property => property.Name));
        Assert.DoesNotContain("input", entry.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public void UnwritableDirectoryDoesNotBlockRecordOrDispose()
    {
        var root = Root();
        File.WriteAllText(Path.Combine(root, "logs"), "user file blocking log-directory creation");
        var writer = new ScreenLockDiagnosticWriter(root, "fixture", "fixture.exe");
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 20000; i++) writer.Record("fixture-event");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        writer.Dispose();
        writer.Dispose();
        writer.Record("ignored-after-disposal");
        Assert.Equal("user file blocking log-directory creation", File.ReadAllText(Path.Combine(root, "logs")));
    }

    [Fact]
    public void SerializesEscapedTextAndCapsReasons()
    {
        var root = Root();
        using (var writer = new ScreenLockDiagnosticWriter(root, "fixture", "fixture.exe"))
            writer.Record("fixture-event", "line\n\"quoted\"" + new string('x', 5000));
        var entry = Assert.Single(Entries(root), entry => entry.GetProperty("event").GetString() == "fixture-event");
        Assert.Equal(1024, entry.GetProperty("reason").GetString()!.Length);
        Assert.StartsWith("line\n\"quoted\"", entry.GetProperty("reason").GetString());
    }

    [Fact]
    public void DisposalDrainsAcceptedEventsAndIgnoresLaterCalls()
    {
        var root = Root();
        var writer = new ScreenLockDiagnosticWriter(root, "fixture", "fixture.exe");
        for (var i = 0; i < 80; i++) writer.Record("fixture-event", i.ToString());
        writer.Dispose();
        writer.Record("after-disposal");
        writer.Dispose();
        var entries = Entries(root);
        Assert.Equal(80, entries.Count(entry => entry.GetProperty("event").GetString() == "fixture-event"));
        Assert.Equal("process-stop", entries[^1].GetProperty("event").GetString());
        Assert.DoesNotContain(entries, entry => entry.GetProperty("event").GetString() == "after-disposal");
    }

    [Fact]
    public async Task DeferredDeliveryPreservesOriginalTimestampElapsedTimeAndThread()
    {
        var root = Root();
        ScreenLockDiagnosticOrigin origin;
        using (var writer = new ScreenLockDiagnosticWriter(root, "fixture", "fixture.exe"))
        {
            origin = await Task.Factory.StartNew(() => new ScreenLockDiagnosticOrigin(DateTime.UtcNow,
                Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await Task.Delay(150);
            writer.Record("deferred-native-event", origin: origin);
            writer.Record("delivery-after-delay");
        }

        var entries = Entries(root);
        var deferred = Assert.Single(entries, entry => entry.GetProperty("event").GetString() == "deferred-native-event");
        var delivery = Assert.Single(entries, entry => entry.GetProperty("event").GetString() == "delivery-after-delay");
        Assert.Equal(origin.TimestampUtc, deferred.GetProperty("timestampUtc").GetDateTime());
        Assert.Equal(origin.ManagedThreadId, deferred.GetProperty("threadId").GetInt32());
        Assert.True(delivery.GetProperty("elapsedMilliseconds").GetDouble()
            - deferred.GetProperty("elapsedMilliseconds").GetDouble() >= 100);
    }

    [Fact]
    public async Task BoundsRunSegmentsAndRetainsLatestEvents()
    {
        var root = Root();
        using (var writer = new ScreenLockDiagnosticWriter(root, "fixture", new string('p', 4096)))
        {
            // Batches allow the bounded consumer to persist over 4 MiB without flooding its queue.
            for (var batch = 0; batch < 125; batch++)
            {
                for (var i = 0; i < 40; i++) writer.Record("fixture-event", new string('x', 1024));
                await Task.Delay(15);
            }
            await Task.Delay(100);
            writer.Record("final-fixture-event");
        }
        var files = Directory.GetFiles(Path.Combine(root, "logs"), "*.jsonl");
        Assert.Equal(ScreenLockDiagnosticWriter.MaximumRunSegments, files.Length);
        Assert.All(files, file => Assert.InRange(new FileInfo(file).Length, 1, ScreenLockDiagnosticWriter.MaximumSegmentBytes));
        Assert.Contains(Entries(root), entry => entry.GetProperty("event").GetString() == "final-fixture-event");
        Assert.Contains(Entries(root), entry => entry.GetProperty("event").GetString() == "process-stop");
    }

    [Fact]
    public void RetentionOnlyRemovesExactlyOwnedNames()
    {
        var root = Root();
        var logDirectory = Path.Combine(root, "logs");
        Directory.CreateDirectory(logDirectory);
        var protectedPath = Path.Combine(logDirectory, "screen-lock-v1-user-notes.jsonl");
        File.WriteAllText(protectedPath, "keep user content");
        for (var i = 0; i < 28; i++)
        {
            var owned = Path.Combine(logDirectory, "screen-lock-v1-20000101T000000000Z-1-" + Guid.NewGuid().ToString("N") + "-01.jsonl");
            File.WriteAllText(owned, "old log");
            File.SetLastWriteTimeUtc(owned, new DateTime(2000, 1, 1).AddMinutes(i));
        }
        using (var writer = new ScreenLockDiagnosticWriter(root, "fixture", "fixture.exe")) writer.Record("fixture-event");
        Assert.Equal("keep user content", File.ReadAllText(protectedPath));
        Assert.Equal(ScreenLockDiagnosticWriter.RetainedHistoricalSegments + 2, Directory.GetFiles(logDirectory, "*.jsonl").Length);
    }

    private static JsonElement[] Entries(string root)
        => Directory.GetFiles(Path.Combine(root, "logs"), "*.jsonl").SelectMany(File.ReadAllLines)
            .Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.Clone(); })
            .OrderBy(entry => entry.GetProperty("sequence").GetInt64()).ToArray();

    private static string Root()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data",
            "lock-diagnostics-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        return root;
    }
}
