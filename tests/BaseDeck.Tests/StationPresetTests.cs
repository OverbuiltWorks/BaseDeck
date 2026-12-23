using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The base station's own game presets come back, and what happens in the moment of connecting or giving the dial back.</summary>
internal static class StationPresetTests
{
    private const int Fortnite = 11; // one of the base station's own game presets, slots 5 to 18

    [Test] static Task AStationPresetIsBackAfterAComparison() => WindowTests.Run("{}", r => { r.Station!.EqSlot = Fortnite; r.BlindFade = TimeSpan.FromMilliseconds(5); }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await GameTests.Compare(r.Window, async w => await Ui.Idle(300));
        await Ui.Idle(1500);
        Check.Equal(Fortnite, s.EqSlot, "the base station's own preset plays again");
    });

    [Test] static Task WhatYouHadInTheWelcomeIsTheStationPreset() => WindowTests.Run(null, r => r.Station!.EqSlot = Fortnite, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await Ui.Idle(500);
        await r.Window.PlayFromWelcomeAsync("Warm");
        await Check.Eventually(() => s.EqSlot == 4, "Warm plays");
        await Ui.Idle(500);
        await r.Window.PlayFromWelcomeAsync(null);
        await Ui.Idle(4500);
        Check.Equal(Fortnite, s.EqSlot, $"what played before (saves: {s.Saves})");
    });

    [Test] static Task AStationPresetIsBackWhenClosedDuringAComparison() => WindowTests.Run("""{"EqBeforeBlindTest":{"Gains":[1,2,3,0,0,0,0,0,0,-4],"Slot":11}}""", _ => { }, async r =>
    {
        await r.Connected();
        await Ui.Idle(1500);
        Check.Equal(Fortnite, r.Station!.EqSlot, "after a comparison that was cut short");
    });

    /// <summary>The dial wavers by itself, and people turn it: also in the moment it is given back.</summary>
    [Test] static async Task TheMixEndsWithTheDialAlsoWhenItMovesJustThen()
    {
        for (int wait = 0; wait <= 120; wait += 20)
            await WindowTests.Run("""{"MixDial":true}""", _ => { }, async r =>
            {
                await MixTests.DialOurs(r);
                var (w, s) = (r.Window, r.Station!);
                s.TurnMix(100, 40);
                await Check.Eventually(() => w.MixPosition == -60, "mix");
                await Ui.Idle(200);
                var off = w.ChooseMixDialAsync(false);
                await Task.Delay(wait);
                s.TurnMix(100, 41);
                await off;
                await Ui.Idle(300);
                Check.Equal(0, w.MixPosition, $"no mix is left behind (dial moved after {wait} ms, chat mix {s.ChatMix})");
            });
    }

    /// <summary>Noise control switched on the headset while BaseDeck is just connecting.</summary>
    [Test] static Task NoiseControlSwitchedWhileConnectingIsShown() => WindowTests.Run("""{"MixDial":true}""", _ => { }, async r =>
    {
        var s = r.Station!;
        await Check.Eventually(() => r.Window.ConnText.Text == "Connected", "read", 8000);
        s.Noise = 0; s.Push(0xBD, 0);
        await Ui.Idle(3000);
        await r.Window.PollBatteryAsync();
        await Ui.Idle(1500);
        Check.True(r.Window.NcOff.IsChecked == true, "shown as it is");
    });

    /// <summary>Asleep in the middle of a blind comparison: MainWindow.FinishWriting.</summary>
    [Test] static Task AStationPresetIsBackWhenThePcSleepsDuringAComparison() => WindowTests.Run("{}", r => { r.Station!.EqSlot = Fortnite; r.BlindFade = TimeSpan.FromMilliseconds(5); }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await GameTests.Compare(r.Window, async b =>
        {
            b.FirstBox.SelectedItem = b.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Deep bass");
            await b.StartAsync();
            await b.HearAsync(1); await b.HearAsync(2);
            Check.Equal(4, s.EqSlot, "comparing on Custom");
            r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
            Check.Equal(Fortnite, s.EqSlot, "what the headset has during sleep");
        });
    });

    /// <summary>The same without the dial's mix, so without its pauses.</summary>
    [Test] static Task NoiseControlSwitchedWhileConnectingIsShownWithoutTheMixDial() => WindowTests.Run("{}", _ => { }, async r =>
    {
        var s = r.Station!;
        await Check.Eventually(() => r.Window.ConnText.Text == "Connected", "read", 8000);
        s.Noise = 0; s.Push(0xBD, 0);
        await Ui.Idle(3000);
        await r.Window.PollBatteryAsync();
        await Ui.Idle(1500);
        Check.True(r.Window.NcOff.IsChecked == true, "shown as it is");
    });
}
