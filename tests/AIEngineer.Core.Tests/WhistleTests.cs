using System.Globalization;
using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

/// <summary>The helper's ear: the rulebook's whistle signals from the whistle sounding and falling quiet.</summary>
public class WhistleTests
{
    private const double Frame = 0.02;

    /// <summary>Feeds a whistle level at 50 frames a second for <paramref name="seconds"/>; every signal read, and when.</summary>
    private sealed class Ear
    {
        public readonly WhistleReader Reader = new WhistleReader();
        public readonly List<(WhistleSignal Signal, string Heard, double Time)> Signals = new();
        public double T;
        private double planned;

        // Frames to the planned end of each stretch, so many short stretches keep to time.
        public Ear Run(double seconds, Func<double, double> level)
        {
            var from = planned;
            planned += seconds;
            for (; T < planned - 1e-9; T += Frame)
            {
                var s = Reader.Feed(T, level(T - from));
                if (s.HasValue)
                    Signals.Add((s.Value, Reader.Heard, T));
            }
            return this;
        }

        public Ear Blow(double on, double off = 0.6) => Run(on, _ => 1).Run(off, _ => 0);

        public Ear Quiet(double seconds = 3) => Run(seconds, _ => 0);
    }

    private static List<(WhistleSignal Signal, string Heard, double Time)> Blow(params (double On, double Off)[] blasts)
    {
        var ear = new Ear();
        foreach (var (on, off) in blasts)
            ear.Blow(on, off);
        return ear.Quiet().Signals;
    }

    [Fact]
    public void TwoLongIsGoOneShortIsStopThreeShortIsBack()
    {
        Assert.Equal(WhistleSignal.Go, Blow((2.4, 0.8), (2.4, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Stop, Blow((0.7, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Back, Blow((0.6, 0.5), (0.6, 0.5), (0.6, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Acknowledge, Blow((0.6, 0.5), (0.6, 0.5)).Single().Signal);
        var odd = Blow((2.4, 0.6), (0.7, 0.5)).Single();
        Assert.Equal(WhistleSignal.Unknown, odd.Signal);
        Assert.Equal("long 2.40 s, short 0.70 s", odd.Heard);
    }

    [Fact]
    public void TheOwnersTimingsHoldAtTheirEdges()
    {
        // A long is a second and a half or more; anything shorter (and no blip) is short.
        Assert.Equal(WhistleSignal.Stop, Blow((0.5, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Stop, Blow((1.0, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Stop, Blow((1.4, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Go, Blow((1.6, 0.7), (3.0, 0.5)).Single().Signal);
        var one = Blow((1.6, 0.5)).Single();
        Assert.Equal((WhistleSignal.Unknown, "long 1.60 s"), (one.Signal, one.Heard));
        Assert.Equal(WhistleSignal.Unknown, Blow((2.4, 0.6), (1.4, 0.5)).Single().Signal);
    }

    [Fact]
    public void ABlipIsNotRegistered()
    {
        Assert.Empty(Blow((0.2, 0.5)));
        Assert.Empty(Blow((0.3, 0.5), (0.1, 0.4)));
        // A blip before a short, or between two longs, changes nothing.
        Assert.Equal(WhistleSignal.Stop, Blow((0.2, 0.4), (0.7, 0.5)).Single().Signal);
        Assert.Equal(WhistleSignal.Go, Blow((2.4, 0.4), (0.15, 0.4), (2.4, 0.5)).Single().Signal);
    }

    [Fact]
    public void ACordSpringingBackIsNoBlast()
    {
        // Let go, the cord springs back: the whistle sounds again a third of a second after, nearly full, for a fifth.
        var ear = new Ear().Run(1.0, _ => 1).Run(0.3, _ => 0).Run(0.2, _ => 0.9).Quiet();
        var stop = ear.Signals.Single();
        Assert.Equal((WhistleSignal.Stop, "short 1.00 s"), (stop.Signal, stop.Heard));
        // Sooner, inside the debounce: cut off the blast, not added to it (a short is not made long).
        ear = new Ear().Run(1.2, _ => 1).Run(0.2, _ => 0).Run(0.3, _ => 0.9).Quiet();
        stop = ear.Signals.Single();
        Assert.Equal((WhistleSignal.Stop, "short 1.20 s"), (stop.Signal, stop.Heard));
        // Between two long, and after the second: still two long.
        ear = new Ear().Run(1.8, _ => 1).Run(0.3, _ => 0).Run(0.25, _ => 0.9).Run(0.5, _ => 0).Run(1.8, _ => 1).Run(0.3, _ => 0).Run(0.2, _ => 0.85).Quiet();
        Assert.Equal(WhistleSignal.Go, ear.Signals.Single().Signal);
    }

    [Theory]
    [InlineData("0 0 0 0 0 0 60 95 99 100 100 100 100 100 100 100 100 100 100 100 100 86 0 0 0 69 96 61 0 0 76 98 100 100 100 100 100 100 100 100 100 100 100 100 100 19 0 0 0 80 87 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0", "Go", 2)]
    [InlineData("0 0 0 0 0 0 62 96 99 100 100 100 100 100 100 100 91 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0", "Stop", 1)]
    [InlineData("0 0 0 0 0 0 77 97 100 100 100 100 100 100 100 100 100 100 100 100 2 0 0 4 93 71 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0", "Unknown", 1)]
    [InlineData("0 0 0 0 0 30 93 99 100 100 100 100 100 100 100 100 100 95 22 0 0 0 0 0 0 24 94 99 100 100 100 100 100 100 100 100 100 100 100 100 100 1 35 0 68 85 0 0 0 0 29 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0", "Unknown", 2)]
    public void TheOwnersPullsAreReadWithTheirReboundsLeftOut(string trace, string signal, int blasts)
    {
        var ear = new Ear();
        foreach (var sample in trace.Split(' ').Select(int.Parse))
            ear.Run(0.113, _ => sample / 100.0);
        ear.Quiet();
        var heard = ear.Signals.Single();
        Assert.Equal(Enum.Parse<WhistleSignal>(signal), heard.Signal);
        Assert.Equal(blasts, heard.Heard.Split(", ").Length);
    }

    [Fact]
    public void ABouncingCordIsOneBlast()
    {
        // A long pull whose pole bounces: the whistle drops out for a tenth of a second every half second.
        static double Bouncing(double t) => t % 0.5 < 0.1 && t > 0.3 ? 0 : 1;
        var ear = new Ear().Run(2.4, Bouncing).Quiet(0.6).Run(2.4, Bouncing).Quiet();
        var go = ear.Signals.Single();
        Assert.Equal(WhistleSignal.Go, go.Signal);
        // Held to the end: its length whole, not cut at its last flicker.
        Assert.Equal("long 2.40 s, long 2.40 s", go.Heard);
        ear = new Ear().Run(0.7, Bouncing).Quiet();
        Assert.Equal((WhistleSignal.Stop, "short 0.70 s"), (ear.Signals.Single().Signal, ear.Signals.Single().Heard));
    }

    [Fact]
    public void ACordEasedButNotLetGoEndsABlast()
    {
        // Two long, the cord eased to a sigh between them (30% and 40% of the blast), not let go: two long, not one.
        foreach (var between in new[] { 0.3, 0.4 })
        {
            var ear = new Ear().Run(2.3, _ => 1).Run(0.6, _ => between).Run(2.3, _ => 1).Quiet();
            var go = ear.Signals.Single();
            Assert.Equal(WhistleSignal.Go, go.Signal);
            Assert.StartsWith("long 2.30 s, long 2.30 s", go.Heard);
        }
        // Three short, eased to a third between: back.
        var back = new Ear().Run(0.7, _ => 1).Run(0.5, _ => 0.35).Run(0.7, _ => 1).Run(0.5, _ => 0.35).Run(0.7, _ => 1).Quiet();
        Assert.Equal(WhistleSignal.Back, back.Signals.Single().Signal);
        // A quiet whistle (little steam, half as loud): the same, by its own loudness.
        var quiet = new Ear().Run(2.3, _ => 0.5).Run(0.6, _ => 0.15).Run(2.3, _ => 0.5).Quiet();
        Assert.Equal(WhistleSignal.Go, quiet.Signals.Single().Signal);
    }

    [Fact]
    public void AQuilledBlastIsOneBlast()
    {
        // A long quilled: its loudness swelling between 65% and full, a second and a half a swell.
        static double Quill(double t) => 0.825 + 0.175 * Math.Cos(t * 2 * Math.PI / 0.65);
        var ear = new Ear().Run(2.5, Quill).Run(0.7, _ => 0.25).Run(2.5, Quill).Quiet();
        Assert.Equal(WhistleSignal.Go, ear.Signals.Single().Signal);
        // A quill dipping deep (to 30%) for a moment, shorter than a gap: still one long.
        ear = new Ear().Run(1.2, _ => 1).Run(0.2, _ => 0.3).Run(1.2, _ => 1).Run(0.7, _ => 0).Run(2.4, _ => 1).Quiet();
        Assert.Equal(WhistleSignal.Go, ear.Signals.Single().Signal);
    }

    [Fact]
    public void AWhistleHeldLowAfterASignalEndsIt()
    {
        // One short, then the cord held at a sigh: the stop comes a second and a half after the short, and the sigh starts nothing.
        var ear = new Ear().Run(0.7, _ => 1).Run(4, _ => 0.3);
        var stop = ear.Signals.Single();
        Assert.Equal(WhistleSignal.Stop, stop.Signal);
        Assert.InRange(stop.Time, 0.7 + WhistleTiming.Default.QuietEnds, 0.7 + WhistleTiming.Default.QuietEnds + 0.1);
        // From the sigh, a full pull is a new blast.
        ear.Run(0.7, _ => 1).Run(0.5, _ => 0.3).Quiet();
        Assert.Equal(new[] { WhistleSignal.Stop, WhistleSignal.Stop }, ear.Signals.Select(s => s.Signal));
    }

    [Fact]
    public void EachSignalLeavesATraceOfItsLoudness()
    {
        var ear = new Ear().Quiet(1).Run(0.7, _ => 1).Quiet();
        Assert.Equal(WhistleSignal.Stop, ear.Signals.Single().Signal);
        var trace = ear.Reader.Trace.Split(' ').Select(int.Parse).ToList();
        Assert.Equal(0, trace[0]);
        Assert.Contains(100, trace);
        Assert.InRange(trace.Count, 25, 45);
    }

    [Fact]
    public void APoleRingingAfterItsLetGoAddsNoBlast()
    {
        // One short, then the pole rings down: peaks a third of a second apart, fading from 0.6.
        static double Ringing(double t) => 0.6 * Math.Exp(-t / 0.4) * Math.Abs(Math.Cos(Math.PI * 3 * t));
        var ear = new Ear().Blow(0.7, 0).Run(1.5, Ringing).Quiet();
        var heard = ear.Signals.Single();
        Assert.Equal(WhistleSignal.Stop, heard.Signal);
        // A bump at rest well after it (the pole knocked) is a blip.
        ear = new Ear().Blow(0.7, 1.0).Run(0.25, _ => 0.5).Quiet();
        Assert.Equal(WhistleSignal.Stop, ear.Signals.Single().Signal);
    }

    [Fact]
    public void QuietEndsASignalAndABlipDoesNotHoldItOpen()
    {
        // One short, a pause, then one short again: two stops, not two short.
        var heard = Blow((0.7, 2.6), (0.7, 0.5));
        Assert.Equal(new[] { WhistleSignal.Stop, WhistleSignal.Stop }, heard.Select(h => h.Signal));
        // A short ending at 0.7 s, a blip at 1.7 s: the stop still comes a second and a half after the short.
        var ear = new Ear().Blow(0.7, 1.0).Run(0.2, _ => 1).Quiet();
        var stop = ear.Signals.Single();
        Assert.Equal(WhistleSignal.Stop, stop.Signal);
        Assert.InRange(stop.Time, 0.7 + WhistleTiming.Default.QuietEnds, 0.7 + WhistleTiming.Default.QuietEnds + 0.1);
    }

    private static void WithCulture(CultureInfo culture, Action body)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TimingsAreKeptInOrder()
    {
        var t = new WhistleTiming { Bounce = 2, Shortest = 0.5, ShortestLong = 0.2, QuietEnds = 0, Dip = 3 }.Sane();
        Assert.True(t.Bounce < t.Shortest);
        Assert.True(t.Shortest <= t.ShortestLong);
        Assert.True(t.QuietEnds > t.Bounce);
        Assert.InRange(t.Dip, 0.1, 0.9);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void HeardAndTraceStayInvariantUnderNonEnglishCultures(string cultureName)
    {
        WithCulture(CultureInfo.GetCultureInfo(cultureName), () =>
        {
            var ear = new Ear().Quiet(0.5).Blow(2.4, 0.6).Blow(0.7, 0.5).Quiet();
            var odd = ear.Signals.Single();
            Assert.Equal(WhistleSignal.Unknown, odd.Signal);
            Assert.Equal("long 2.40 s, short 0.70 s", odd.Heard);
            var trace = ear.Reader.Trace.Split(' ').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(0, trace[0]);
            Assert.Contains(100, trace);
        });
    }

    // ---- Driving whistle player and director ----

    private static (WhistleSignal Signal, string Heard, int BlastCount) PlayIntoReader(DrivingSignal signal, WhistleTiming? timing = null)
    {
        var t = (timing ?? WhistleTiming.Default).Sane();
        var player = new WhistlePlayer();
        var reader = new WhistleReader { Timing = t };
        Assert.True(player.Play(signal, 1.0, t));
        Assert.True(player.Active);
        Assert.Equal(signal, player.Current);

        WhistleSignal? heard = null;
        var sawFinished = false;
        var now = 1.0;
        for (var step = 0; step < 1200; step++, now += Frame)
        {
            var on = player.Sample(now, out var finished);
            if (finished)
                sawFinished = true;
            var s = reader.Feed(now, on ? 1.0 : 0.0);
            if (s.HasValue)
                heard = s.Value;
            if (sawFinished && heard.HasValue)
                break;
        }
        Assert.True(sawFinished);
        Assert.False(player.Active);
        Assert.True(heard.HasValue);
        var parts = reader.Heard.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        return (heard.Value, reader.Heard, parts.Length);
    }

    [Fact]
    public void PlayerSignalsRoundTripThroughWhistleReader()
    {
        var fwd = PlayIntoReader(DrivingSignal.ForwardStart);
        Assert.Equal(WhistleSignal.Go, fwd.Signal);
        Assert.Equal(2, fwd.BlastCount);

        var back = PlayIntoReader(DrivingSignal.BackStart);
        Assert.Equal(WhistleSignal.Back, back.Signal);
        Assert.Equal(3, back.BlastCount);

        var stop = PlayIntoReader(DrivingSignal.Stop);
        Assert.Equal(WhistleSignal.Stop, stop.Signal);
        Assert.Equal(1, stop.BlastCount);

        var crossing = PlayIntoReader(DrivingSignal.Crossing);
        Assert.Equal(4, crossing.BlastCount);
        var cKinds = crossing.Heard.Split(", ").Select(p => p.Split(' ')[0]).ToArray();
        Assert.Equal(new[] { "long", "long", "short", "long" }, cKinds);

        var station = PlayIntoReader(DrivingSignal.Station);
        Assert.Equal(1, station.BlastCount);
        Assert.StartsWith("long ", station.Heard);
    }

    [Fact]
    public void PlayerAdaptsToCustomWhistleTimings()
    {
        var custom = new WhistleTiming
        {
            Bounce = 0.2,
            Shortest = 0.3,
            ShortestLong = 1.0,
            QuietEnds = 1.6,
            Dip = 0.5,
        };
        Assert.Equal(WhistleSignal.Go, PlayIntoReader(DrivingSignal.ForwardStart, custom).Signal);
        Assert.Equal(WhistleSignal.Back, PlayIntoReader(DrivingSignal.BackStart, custom).Signal);
        Assert.Equal(WhistleSignal.Stop, PlayIntoReader(DrivingSignal.Stop, custom).Signal);
    }

    [Fact]
    public void PlayerPriorityAndInterruptGapAndCancel()
    {
        var player = new WhistlePlayer();
        var timing = WhistleTiming.Default;

        Assert.True(player.Play(DrivingSignal.Station, 0.0, timing));
        Assert.True(player.Sample(0.1, out _));
        // Equal priority rejected.
        Assert.False(player.Play(DrivingSignal.Station, 0.2, timing));
        // Higher priority (Crossing) interrupts with a clean 0.5 s silence gap.
        Assert.True(player.Play(DrivingSignal.Crossing, 0.5, timing));
        Assert.Equal(DrivingSignal.Crossing, player.Current);
        Assert.False(player.Sample(0.6, out _));
        Assert.False(player.Sample(0.95, out _));
        Assert.True(player.Sample(1.05, out _));
        // Lower priority rejected while Crossing is sounding.
        Assert.False(player.Play(DrivingSignal.Stop, 1.2, timing));

        player.Cancel();
        Assert.False(player.Active);
        Assert.False(player.Sample(1.3, out var finished));
        Assert.False(finished);
    }

    [Fact]
    public void DirectorSoundsForwardStartAndBackStartWithDirectionReversal()
    {
        var dir = new WhistleDirector();

        // Standing and starting forward -> ForwardStart once.
        var ctx = new WhistleContext
        {
            Now = 10.0,
            Active = true,
            Speed = 0.0,
            TargetSpeed = 8.0,
            ToStop = 200.0,
            MovingForward = true,
            Starting = true,
        };
        Assert.Equal(DrivingSignal.ForwardStart, dir.Update(in ctx));

        // Next tick still slow: no duplicate start signal.
        ctx.Now = 10.2;
        ctx.Speed = 0.2;
        Assert.Null(dir.Update(in ctx));

        // Settle at a stand briefly (< StartCooldownSeconds), then reverse direction -> BackStart fires immediately.
        ctx.Now = 11.0;
        ctx.Speed = 0.0;
        ctx.Starting = false;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 11.6;
        Assert.Null(dir.Update(in ctx));

        ctx.Now = 11.8;
        ctx.MovingForward = false;
        ctx.Starting = true;
        Assert.Equal(DrivingSignal.BackStart, dir.Update(in ctx));

        // Same direction again inside 6 s cooldown -> suppressed.
        ctx.Now = 12.5;
        ctx.Starting = false;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 13.1;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 13.3;
        ctx.Starting = true;
        Assert.Null(dir.Update(in ctx));

        // After the cooldown, but the train never moved: still once per start (#248).
        ctx.Now = 18.0;
        ctx.Starting = false;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 18.6;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 18.8;
        ctx.Starting = true;
        Assert.Null(dir.Update(in ctx));

        // Backs up 8 m, stops, and starts back again: a new start, so it sounds.
        ctx.Starting = false;
        for (var t = 19.0; t < 27.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = -0.99;
            Assert.Null(dir.Update(in ctx));
        }
        ctx.Now = 27.0;
        ctx.Speed = 0.0;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 27.6;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 27.8;
        ctx.Starting = true;
        Assert.Equal(DrivingSignal.BackStart, dir.Update(in ctx));
    }

    [Fact]
    public void DirectorSoundsOneStartWhileAHeavyTrainStrugglesToGetMoving()
    {
        // #248 (and the self-test's grade start): the engineer kept "starting"
        // a train that crept back and forth at a few cm/s, and two long
        // sounded every 6 s for minutes.
        var dir = new WhistleDirector();
        var ctx = new WhistleContext { Now = 0.0, Active = true, Speed = 0.0, TargetSpeed = 11.0, ToStop = 2000.0, MovingForward = true, Starting = true };
        var starts = 0;
        for (var t = 0.0; t < 120.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = Math.Sin(t) * 0.12;
            // Resting the motors for a while, then trying again.
            ctx.Starting = t < 30.0 || t > 90.0;
            if (dir.Update(in ctx) == DrivingSignal.ForwardStart)
                starts++;
        }
        Assert.Equal(1, starts);

        // Once it gets going and stops again later, the next start sounds.
        for (var t = 120.0; t < 140.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = 5.0;
            ctx.Starting = false;
            Assert.Null(dir.Update(in ctx));
        }
        ctx.Now = 140.0; ctx.Speed = 0.0;
        dir.Update(in ctx);
        ctx.Now = 141.0;
        dir.Update(in ctx);
        ctx.Now = 141.2; ctx.Starting = true;
        Assert.Equal(DrivingSignal.ForwardStart, dir.Update(in ctx));
    }

    [Fact]
    public void DirectorKeepsShuntingInAYardQuiet()
    {
        var dir = new WhistleDirector();
        var ctx = new WhistleContext { Now = 0.0, Active = true, Speed = 0.0, TargetSpeed = 3.0, ToStop = 80.0, MovingForward = true, Starting = true, OnYardTrack = true, CurrentStation = "HB" };

        // The first move out of a stand sounds.
        Assert.Equal(DrivingSignal.ForwardStart, dir.Update(in ctx));

        // Pulls 40 m at 3 m/s and brakes to a stop: no one short in a yard.
        ctx.Starting = false;
        for (var t = 0.2; t < 14.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = 3.0;
            Assert.Null(dir.Update(in ctx));
        }
        ctx.Now = 14.0; ctx.Speed = 0.5; ctx.Stopping = true;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 14.2; ctx.Speed = 0.0;
        Assert.Null(dir.Update(in ctx));
        ctx.Stopping = false;

        // Shoves back 20 s after the first start: inside the yard's 45 s, silent.
        ctx.Now = 20.0; ctx.MovingForward = false; ctx.Starting = true;
        Assert.Null(dir.Update(in ctx));
        ctx.Starting = false;
        for (var t = 20.2; t < 40.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = -2.0;
            Assert.Null(dir.Update(in ctx));
        }
        ctx.Now = 40.0; ctx.Speed = 0.0;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 41.0;
        Assert.Null(dir.Update(in ctx));

        // Pulls forward again 50 s after the last signal: sounds.
        ctx.Now = 50.0; ctx.MovingForward = true; ctx.Starting = true;
        Assert.Equal(DrivingSignal.ForwardStart, dir.Update(in ctx));

        // The same move on the main line ends in one short.
        var line = new WhistleDirector();
        ctx = new WhistleContext { Now = 0.0, Active = true, Speed = 3.0, TargetSpeed = 3.0, ToStop = 20.0, MovingForward = true };
        Assert.Null(line.Update(in ctx));
        ctx.Now = 5.0; ctx.Speed = 0.5; ctx.Stopping = true;
        Assert.Equal(DrivingSignal.Stop, line.Update(in ctx));
    }

    [Fact]
    public void DirectorSoundsAYardCrossingOnceWhileShuntingOverIt()
    {
        var dir = new WhistleDirector();
        var ctx = new WhistleContext
        {
            Now = 0.0, Active = true, Speed = 3.0, TargetSpeed = 3.0, ToStop = 300.0, MovingForward = true,
            OnYardTrack = true, CurrentStation = "HB", HasCrossingAhead = true, CrossingId = 4, CrossingDistance = 50.0,
        };
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));

        // Back over it a minute later (the main line would sound again after 25 s).
        ctx.Now = 60.0;
        Assert.Null(dir.Update(in ctx));

        // Two minutes on, it sounds again.
        ctx.Now = 125.0;
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));

        // A different crossing sounds at once.
        ctx.Now = 126.0; ctx.CrossingId = 5;
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));
    }

    [Fact]
    public void DirectorSoundsStopOnceOnlyAfterMovingAtSpeed()
    {
        var dir = new WhistleDirector();

        // Slow inching (< 1.5 m/s) then stopping -> no Stop blast.
        var ctx = new WhistleContext { Now = 0.0, Active = true, Speed = 0.0, TargetSpeed = 1.0, ToStop = 15.0, MovingForward = true, Starting = true };
        Assert.Equal(DrivingSignal.ForwardStart, dir.Update(in ctx));
        ctx.Now = 2.0; ctx.Speed = 1.0; ctx.Starting = false;
        Assert.Null(dir.Update(in ctx));
        ctx.Now = 4.0; ctx.Speed = 0.4; ctx.Stopping = true;
        Assert.Null(dir.Update(in ctx));

        // Now accelerate past 1.5 m/s, then brake to <= 0.6 m/s -> Stop fires once.
        ctx.Now = 6.0; ctx.Speed = 4.0; ctx.Stopping = false;
        Assert.Null(dir.Update(in ctx));
        // Stalling uphill (Stopping == false) does NOT blow Stop.
        ctx.Now = 8.0; ctx.Speed = 0.4; ctx.Stopping = false;
        Assert.Null(dir.Update(in ctx));
        // Actual braking stop -> fires Stop once.
        ctx.Now = 9.0; ctx.Speed = 0.5; ctx.Stopping = true;
        Assert.Equal(DrivingSignal.Stop, dir.Update(in ctx));
        // Still stopping next tick -> not repeated.
        ctx.Now = 9.2; ctx.Speed = 0.1; ctx.Stopping = true;
        Assert.Null(dir.Update(in ctx));
    }

    [Fact]
    public void DirectorSoundsCrossingAheadWithDedupeAndStopShortSuppression()
    {
        var dir = new WhistleDirector();

        // Moving at 10 m/s -> lead = Clamp(95, 60, 240) = 95 m.
        var ctx = new WhistleContext
        {
            Now = 0.0,
            Active = true,
            Speed = 10.0,
            TargetSpeed = 10.0,
            ToStop = 500.0,
            MovingForward = true,
            HasCrossingAhead = true,
            CrossingId = 7,
            CrossingDistance = 120.0,
        };
        // Too far yet.
        Assert.Null(dir.Update(in ctx));

        // Within lead, but stopping short of the crossing -> suppressed.
        ctx.Now = 2.0;
        ctx.CrossingDistance = 80.0;
        ctx.ToStop = 78.0;
        Assert.Null(dir.Update(in ctx));

        // Clear stop past the crossing -> fires Crossing once.
        ctx.Now = 2.2;
        ctx.ToStop = 500.0;
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));

        // Same crossing next tick -> deduped.
        ctx.Now = 3.0;
        ctx.CrossingDistance = 70.0;
        Assert.Null(dir.Update(in ctx));

        // Different crossing ID -> fires immediately.
        ctx.Now = 6.0;
        ctx.CrossingId = 8;
        ctx.CrossingDistance = 85.0;
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));

        // Original crossing ID after 25 s cooldown -> fires again.
        ctx.Now = 28.0;
        ctx.CrossingId = 7;
        ctx.CrossingDistance = 80.0;
        Assert.Equal(DrivingSignal.Crossing, dir.Update(in ctx));
    }

    [Fact]
    public void DirectorSoundsStationFromMainLineAndSuppressesYardShunting()
    {
        var dir = new WhistleDirector();

        // Shunting inside yard MF -> never blows Station.
        var ctx = new WhistleContext
        {
            Now = 0.0,
            Active = true,
            Speed = 6.0,
            TargetSpeed = 6.0,
            ToStop = 300.0,
            MovingForward = true,
            OnYardTrack = true,
            CurrentStation = "MF",
            HasStationAhead = true,
            StationAhead = "MF",
            StationDistance = 100.0,
        };
        Assert.Null(dir.Update(in ctx));

        // Leaving MF onto main line and immediately turning back toward MF (< 20 s) -> still suppressed.
        ctx.Now = 5.0;
        ctx.Speed = 15.0;
        ctx.OnYardTrack = false;
        ctx.CurrentStation = null;
        ctx.StationAhead = "MF";
        ctx.StationDistance = 150.0;
        Assert.Null(dir.Update(in ctx));

        // Approach HB at 15 m/s (lead = Clamp(180, 120, 350) = 180 m).
        ctx.Now = 6.0;
        ctx.StationAhead = "HB";
        ctx.StationDistance = 220.0;
        Assert.Null(dir.Update(in ctx));

        ctx.Now = 8.0;
        ctx.StationDistance = 175.0;
        Assert.Equal(DrivingSignal.Station, dir.Update(in ctx));

        // Not repeated for HB.
        ctx.Now = 9.0;
        ctx.StationDistance = 150.0;
        Assert.Null(dir.Update(in ctx));

        // After 20+ s and 500+ m on main line away from HB (and not pointing at HB), HB re-arms.
        ctx.HasStationAhead = false;
        ctx.StationAhead = null;
        for (var t = 10.0; t < 45.0; t += 0.2)
        {
            ctx.Now = t;
            Assert.Null(dir.Update(in ctx));
        }

        ctx.Now = 45.0;
        ctx.HasStationAhead = true;
        ctx.StationAhead = "HB";
        ctx.StationDistance = 160.0;
        Assert.Equal(DrivingSignal.Station, dir.Update(in ctx));

        // Going inactive resets everything.
        ctx.Now = 41.0;
        ctx.Active = false;
        Assert.Null(dir.Update(in ctx));
    }

    [Fact]
    public void DirectorDoesNotAnnounceAnIndustryAgainWhileShuntingOverItsLead()
    {
        // #248: shunting at an industry ran out onto its lead (not one of its
        // tracks), stood there over 20 s, and came back with one long each time.
        var dir = new WhistleDirector();
        var ctx = new WhistleContext { Now = 0.0, Active = true, Speed = 3.0, TargetSpeed = 3.0, ToStop = 300.0, MovingForward = true, OnYardTrack = true, CurrentStation = "OWN" };
        Assert.Null(dir.Update(in ctx));
        ctx.OnYardTrack = false; ctx.CurrentStation = null;
        for (var t = 0.2; t < 20.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = t < 10 ? 3.0 : 0.0;
            dir.Update(in ctx);
        }
        for (var t = 20.0; t < 60.0; t += 0.2)
        {
            ctx.Now = t;
            ctx.Speed = 0.0;
            dir.Update(in ctx);
        }
        ctx.Now = 60.0; ctx.Speed = -3.0; ctx.MovingForward = false;
        ctx.HasStationAhead = true; ctx.StationAhead = "OWN"; ctx.StationDistance = 100.0; ctx.ToStop = 200.0;
        Assert.NotEqual(DrivingSignal.Station, dir.Update(in ctx));
    }
}
