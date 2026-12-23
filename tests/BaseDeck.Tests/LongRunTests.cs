namespace BaseDeck.Tests;

internal static class LongRunTests
{
    [Test] static Task LongRunsDoNotCollectMemoryOrHandles() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        async Task<(long Bytes, int Handles)> Use(int polls)
        {
            for (int i = 0; i < polls; i++)
            {
                await r.Window.PollVolumeAsync();
                await r.Window.PollBatteryAsync();
                r.Station!.TurnKnob(20 + i % 20);
                if (i % 20 == 0) { r.Station.Unplug(); await Check.Eventually(() => r.Window.ConnText.Text != "Connected", "gone"); await r.Connected(); }
            }
            r.Station!.Written.Clear();
            await Ui.Idle(300);
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            return (GC.GetTotalMemory(true), p.HandleCount);
        }
        await Use(40); // everything has been used once
        var a = await Use(40);
        var b = await Use(80);
        // The count also swings on its own, now and then by almost 30, and comes back; a leak grows again the next time.
        if (b.Handles - a.Handles >= 20) { Console.WriteLine($"      handles {b.Handles}, threads {System.Diagnostics.Process.GetCurrentProcess().Threads.Count}: once more"); b = await Use(80); }
        Console.WriteLine($"      memory {a.Bytes / 1024} -> {b.Bytes / 1024} KB, handles {a.Handles} -> {b.Handles}, threads {System.Diagnostics.Process.GetCurrentProcess().Threads.Count}");
        Check.True(b.Bytes - a.Bytes < 100_000, $"memory grew by {(b.Bytes - a.Bytes) / 1024} KB");
        Check.True(b.Handles - a.Handles < 20, $"handles grew by {b.Handles - a.Handles}");
    });
}
