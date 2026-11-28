using TrainerBridge.Core;
using Xunit;

namespace TrainerBridge.Tests;

public class ErgTests
{
    [Fact]
    public void AWorkoutWaitingForTheRiderKeepsItsTarget()
    {
        var silence = new ErgSilence();
        silence.Target();                                    // the workout loaded: 113 W, then nothing for minutes
        for (int i = 0; i < 4 * 180; i++)
            Assert.False(silence.Tick(0.25, pedalling: false));
        for (int i = 0; i < 4 * 5; i++)                       // the first strokes: MyWhoosh answers within 5 s
            Assert.False(silence.Tick(0.25, pedalling: true));
        silence.Target();
        for (int i = 0; i < 4 * 15; i++)
            Assert.False(silence.Tick(0.25, pedalling: true));
    }

    [Fact]
    public void PedallingWithoutTargetsMeansErgIsOff()
    {
        var silence = new ErgSilence();
        silence.Target();
        int ticks = 0;
        while (!silence.Tick(0.25, pedalling: ticks % 2 == 0))   // a pause in the middle does not count
            ticks++;
        Assert.InRange(ticks / 2 * 0.25, ErgSilence.Limit.TotalSeconds - 0.5, ErgSilence.Limit.TotalSeconds + 0.5);
    }
}
