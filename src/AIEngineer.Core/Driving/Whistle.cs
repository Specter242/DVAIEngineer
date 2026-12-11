using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIEngineer.Core.Driving
{
    public enum WhistleSignal
    {
        /// <summary>Two long: release brakes and proceed.</summary>
        Go,

        /// <summary>One short: apply brakes, stop.</summary>
        Stop,

        /// <summary>Three short, standing: back up.</summary>
        Back,

        /// <summary>Two short: an answer, acknowledging a signal.</summary>
        Acknowledge,

        /// <summary>Blasts that mean nothing to a helper.</summary>
        Unknown,
    }

    public struct WhistleTiming
    {
        /// <summary>A dip shorter than this inside a blast is the cord bouncing or a quill: the blast goes on.</summary>
        public double Bounce;

        /// <summary>A blast shorter than this is a blip (a bounce, a brush of the cord): it doesn't count.</summary>
        public double Shortest;

        /// <summary>The shortest a long blast is: anything shorter (and no blip) is short.</summary>
        public double ShortestLong;

        /// <summary>This long after a blast without another ends the signal, whether the whistle is quiet or held low.</summary>
        public double QuietEnds;

        /// <summary>A fall below this share of the blast's loudness is a gap, quiet or not: the cord eased, not let go.</summary>
        public double Dip;

        public static WhistleTiming Default => new WhistleTiming
        {
            Bounce = 0.25,
            Shortest = 0.4,
            ShortestLong = 1.5,
            QuietEnds = 2.0,
            Dip = 0.5,
        };

        /// <summary>Put in order: each limit at least the one before it, a bounce shorter than a blip and than the quiet that ends a signal.</summary>
        public WhistleTiming Sane()
        {
            var t = this;
            t.Shortest = Math.Max(0.05, t.Shortest);
            t.Bounce = Math.Max(0, Math.Min(t.Bounce, t.Shortest * 0.9));
            t.ShortestLong = Math.Max(t.ShortestLong, t.Shortest);
            t.QuietEnds = Math.Max(t.QuietEnds, t.Bounce + 0.1);
            t.Dip = Math.Max(0.1, Math.Min(0.9, t.Dip));
            return t;
        }
    }

    public sealed class WhistleReader
    {
        /// <summary>From quiet, a blast starts above this loudness.</summary>
        public const double Sounds = 0.15;

        /// <summary>A gap never ends below this: under it the whistle is quiet.</summary>
        public const double Quiet = 0.06;

        /// <summary>After a gap, a new blast once the loudness climbs this share of the way back to the last blast's loudest.</summary>
        public const double Rise = 0.4;

        /// <summary>And at least this far above the gap's quietest.</summary>
        public const double LeastRise = 0.12;

        /// <summary>A burst after a blast within this long of its end, and shorter than <see cref="ReboundLongest"/>, is the cord springing back.</summary>
        public const double ReboundWithin = 0.7;

        /// <summary>The longest a cord's spring back sounds.</summary>
        public const double ReboundLongest = 0.45;

        /// <summary>A spring back inside the debounce comes after the whistle has been quiet this long; a shorter silence is a held cord's bounce.</summary>
        public const double ReboundQuiet = 0.15;

        private const double SampleEvery = 0.1;
        private const int SampleCount = 600;

        private enum State { Between, Blast, Dipping }

        private readonly List<double> blasts = new List<double>();
        private State state;
        private double blastFrom, dipFrom;
        private double peak;
        private double lastPeak;
        private double floor;
        private double lastEnd;
        // The last dip inside this blast that went quiet and came back within the bounce, and when it came back.
        private double quietDipFrom = -1, backAt;

        // The loudness every tenth of a second, in percent, the last minute: the log's trace of each signal.
        private readonly byte[] samples = new byte[SampleCount];
        private int sampled;
        private double nextSample = double.NegativeInfinity;
        private int signalFrom = -1;

        public WhistleTiming Timing = WhistleTiming.Default;

        /// <summary>The last signal read, as heard: "long 2.40 s, long 2.10 s".</summary>
        public string Heard { get; private set; } = "";

        /// <summary>The last signal's loudness every tenth of a second in percent, from just before its first blast to its end.</summary>
        public string Trace { get; private set; } = "";

        /// <summary>Whether a signal is being blown: a blast sounding, or blasts counted and the signal not yet ended.</summary>
        public bool Hearing => state != State.Between || blasts.Count > 0;

        /// <summary>Takes how loud the whistle sounds at <paramref name="time"/> (s); returns a signal when one has ended, else null.</summary>
        public WhistleSignal? Feed(double time, double level)
        {
            Sample(time, level);
            switch (state)
            {
                case State.Blast:
                    peak = Math.Max(peak, level);
                    if (level < DipBelow)
                    {
                        state = State.Dipping;
                        dipFrom = time;
                        floor = level;
                    }
                    return null;

                case State.Dipping:
                    floor = Math.Min(floor, level);
                    if (level > RiseTo(peak))
                    {
                        // Back up before a gap's worth: a quill or a bounce, the same blast.
                        // Quiet a while (a let-go, not a bounce's flicker) and back: perhaps the cord springing back.
                        if (floor < Quiet && time - dipFrom >= ReboundQuiet)
                        {
                            quietDipFrom = dipFrom;
                            backAt = time;
                        }
                        state = State.Blast;
                        peak = Math.Max(peak, level);
                        return null;
                    }
                    if (time - dipFrom < Timing.Bounce)
                        return null;
                    // Down long enough: the blast ended where the loudness fell, or, if all after a
                    // quiet dip was a moment's sound, where it fell before that: the cord sprang back.
                    state = State.Between;
                    var end = quietDipFrom >= 0 && dipFrom - backAt < ReboundLongest ? quietDipFrom : dipFrom;
                    quietDipFrom = -1;
                    var length = end - blastFrom;
                    var rebound = blasts.Count > 0 && blastFrom - lastEnd < ReboundWithin && length < ReboundLongest;
                    if (length >= Timing.Shortest && !rebound)
                    {
                        blasts.Add(length);
                        lastEnd = end;
                        lastPeak = peak;
                    }
                    return blasts.Count == 0 ? SignalUnstarted() : null;

                default:
                    floor = Math.Min(floor, level);
                    if (level > RiseTo(blasts.Count > 0 ? lastPeak : 0))
                    {
                        // A blast after the quiet that ends a signal: that signal is over, if it wasn't fed the quiet.
                        var ended = blasts.Count > 0 && time - lastEnd > Timing.QuietEnds ? End() : (WhistleSignal?)null;
                        state = State.Blast;
                        blastFrom = time;
                        peak = level;
                        quietDipFrom = -1;
                        if (blasts.Count == 0 && signalFrom < 0)
                            signalFrom = Math.Max(0, sampled - 6);
                        return ended;
                    }
                    return blasts.Count > 0 && time - lastEnd > Timing.QuietEnds ? End() : (WhistleSignal?)null;
            }
        }

        private double DipBelow => Math.Max(Quiet, Timing.Dip * peak);

        /// <summary>The loudness a new blast must climb above: well above the quietest since the last, and above <see cref="Sounds"/>.</summary>
        private double RiseTo(double before) => Math.Max(Sounds, floor + Math.Max(LeastRise, Rise * (before - floor)));

        /// <summary>A blip with no blast counted yet: no signal started, so its trace is dropped.</summary>
        private WhistleSignal? SignalUnstarted()
        {
            signalFrom = -1;
            floor = 1;
            return null;
        }

        private void Sample(double time, double level)
        {
            if (time < nextSample)
                return;
            // A steady tenth of a second, whatever the frame rate; after a long frame, from now.
            nextSample = nextSample + SampleEvery > time ? nextSample + SampleEvery : time + SampleEvery;
            samples[sampled % SampleCount] = (byte)Math.Round(Math.Max(0, Math.Min(1, level)) * 100);
            sampled++;
        }

        private enum Blast { Short, Long }

        private Blast Kind(double length) => length < Timing.ShortestLong ? Blast.Short : Blast.Long;

        private WhistleSignal End()
        {
            var kinds = blasts.ConvertAll(Kind);
            var words = new List<string>(blasts.Count);
            for (var i = 0; i < blasts.Count; i++)
                words.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:F2} s", kinds[i] == Blast.Short ? "short" : "long", blasts[i]));
            Heard = string.Join(", ", words);
            var from = Math.Max(signalFrom < 0 ? 0 : signalFrom, sampled - SampleCount);
            var trace = new StringBuilder((sampled - from) * 4);
            for (var i = from; i < sampled; i++)
                trace.Append(i > from ? " " : "").Append(samples[i % SampleCount].ToString(CultureInfo.InvariantCulture));
            Trace = trace.ToString();
            blasts.Clear();
            signalFrom = -1;
            lastPeak = 0;
            floor = 1;
            return Read(kinds);
        }

        private static WhistleSignal Read(List<Blast> b)
        {
            var shorts = b.TrueForAll(k => k == Blast.Short);
            var longs = b.TrueForAll(k => k == Blast.Long);
            if (b.Count == 1 && shorts)
                return WhistleSignal.Stop;
            if (b.Count == 2 && longs)
                return WhistleSignal.Go;
            if (b.Count == 2 && shorts)
                return WhistleSignal.Acknowledge;
            if (b.Count == 3 && shorts)
                return WhistleSignal.Back;
            return WhistleSignal.Unknown;
        }
    }

    public enum DrivingSignal
    {
        /// <summary>Two long (— —): release brakes and proceed forward.</summary>
        ForwardStart,

        /// <summary>Three short (• • •): backing up.</summary>
        BackStart,

        /// <summary>Long–long–short–long (— — • —): approaching a road crossing.</summary>
        Crossing,

        /// <summary>One long (—): approaching a station or yard from the main line.</summary>
        Station,

        /// <summary>One short (•): stopping.</summary>
        Stop,
    }

    /// <summary>
    /// Sequences blast-and-gap timelines for <see cref="DrivingSignal"/> using
    /// the same <see cref="WhistleTiming"/> thresholds as <see cref="WhistleReader"/>,
    /// with zero per-frame or per-signal allocation.
    /// </summary>
    public sealed class WhistlePlayer
    {
        private const int MaxBlasts = 4;
        private const double InterruptGap = 0.5;

        private readonly double[] blastStart = new double[MaxBlasts];
        private readonly double[] blastEnd = new double[MaxBlasts];
        private int blastCount;
        private double totalEnd;

        public bool Active { get; private set; }

        public DrivingSignal Current { get; private set; }

        /// <summary>Short description of a signal for logs.</summary>
        public static string Describe(DrivingSignal signal)
        {
            switch (signal)
            {
                case DrivingSignal.ForwardStart: return "two long (starting forward)";
                case DrivingSignal.BackStart: return "three short (backing up)";
                case DrivingSignal.Crossing: return "long-long-short-long (crossing)";
                case DrivingSignal.Station: return "one long (approaching station)";
                case DrivingSignal.Stop: return "one short (stopping)";
                default: return signal.ToString();
            }
        }

        private static int Priority(DrivingSignal signal)
        {
            switch (signal)
            {
                case DrivingSignal.Crossing: return 4;
                case DrivingSignal.Stop: return 3;
                case DrivingSignal.ForwardStart:
                case DrivingSignal.BackStart: return 2;
                case DrivingSignal.Station: return 1;
                default: return 0;
            }
        }

        /// <summary>
        /// Starts <paramref name="signal"/> at <paramref name="now"/> if idle,
        /// or interrupts a lower-priority signal after a clean silence gap.
        /// Returns true if the signal was accepted.
        /// </summary>
        public bool Play(DrivingSignal signal, double now, WhistleTiming timing)
        {
            var start = now;
            if (Active)
            {
                if (Priority(signal) <= Priority(Current))
                    return false;
                start = now + InterruptGap;
            }

            var t = timing.Sane();
            var shortLen = Math.Max(t.Shortest + 0.15, Math.Min(0.7, t.ShortestLong - 0.25));
            if (shortLen >= t.ShortestLong)
                shortLen = Math.Max(0.15, (t.Shortest + t.ShortestLong) * 0.5);
            var longLen = Math.Max(t.ShortestLong + 0.3, 1.8);
            var gap = Math.Max(t.Bounce + 0.25, 0.55);
            if (gap >= t.QuietEnds - 0.2)
                gap = Math.Max(t.Bounce + 0.05, t.QuietEnds * 0.45);

            blastCount = 0;
            var cursor = start;
            switch (signal)
            {
                case DrivingSignal.ForwardStart:
                    AddBlast(ref cursor, longLen, gap);
                    AddBlast(ref cursor, longLen, 0);
                    break;
                case DrivingSignal.BackStart:
                    AddBlast(ref cursor, shortLen, gap);
                    AddBlast(ref cursor, shortLen, gap);
                    AddBlast(ref cursor, shortLen, 0);
                    break;
                case DrivingSignal.Crossing:
                    AddBlast(ref cursor, longLen, gap);
                    AddBlast(ref cursor, longLen, gap);
                    AddBlast(ref cursor, shortLen, gap);
                    AddBlast(ref cursor, Math.Max(longLen, 2.0), 0);
                    break;
                case DrivingSignal.Station:
                    AddBlast(ref cursor, Math.Max(longLen + 0.4, 2.2), 0);
                    break;
                case DrivingSignal.Stop:
                    AddBlast(ref cursor, shortLen, 0);
                    break;
                default:
                    return false;
            }

            totalEnd = cursor;
            Current = signal;
            Active = blastCount > 0;
            return Active;
        }

        private void AddBlast(ref double cursor, double length, double gapAfter)
        {
            blastStart[blastCount] = cursor;
            cursor += length;
            blastEnd[blastCount] = cursor;
            blastCount++;
            cursor += gapAfter;
        }

        /// <summary>
        /// Evaluates whether the horn/whistle should sound at <paramref name="now"/>.
        /// Sets <paramref name="finished"/> on the call that completes the sequence.
        /// </summary>
        public bool Sample(double now, out bool finished)
        {
            finished = false;
            if (!Active)
                return false;
            if (now >= totalEnd)
            {
                Active = false;
                blastCount = 0;
                finished = true;
                return false;
            }
            for (var i = 0; i < blastCount; i++)
            {
                if (now >= blastStart[i] && now < blastEnd[i])
                    return true;
            }
            return false;
        }

        public void Cancel()
        {
            Active = false;
            blastCount = 0;
            totalEnd = 0;
        }
    }

    /// <summary>Per-tick driving snapshot fed to <see cref="WhistleDirector"/>.</summary>
    public struct WhistleContext
    {
        public double Now;
        public double Speed;
        public double TargetSpeed;
        public double ToStop;
        public bool Active;
        public bool MovingForward;
        public bool Starting;
        public bool Stopping;
        public bool OnYardTrack;
        public string CurrentStation;
        public bool HasCrossingAhead;
        public int CrossingId;
        public double CrossingDistance;
        public bool HasStationAhead;
        public string StationAhead;
        public double StationDistance;
    }

    /// <summary>
    /// Decides when a driving AI engineer sounds each <see cref="DrivingSignal"/>
    /// (run on the engineer's driving tick, zero allocation).
    /// </summary>
    public sealed class WhistleDirector
    {
        public const double StandSpeed = 0.15;
        public const double StandSettleSeconds = 0.5;
        public const double ArmStopSpeed = 1.5;
        public const double StopBlowSpeed = 0.6;
        public const double StartCooldownSeconds = 6.0;
        public const double CrossingRepeatCooldownSeconds = 25.0;
        public const double StationRearmMainlineSeconds = 20.0;

        /// <summary>
        /// How far, m, a train must run off a station's tracks before approaching
        /// it again sounds one long (#248: shunting an industry over its lead
        /// re-armed it every time it stood 20 s off the industry's tracks).
        /// </summary>
        public const double StationRearmMeters = 500.0;

        /// <summary>
        /// How far the train must actually get from where it stood at a start signal before the
        /// same direction's start signal can sound again (#248: a heavy train
        /// struggling to start on a grade blew two long every 6 s until it moved).
        /// </summary>
        public const double StartRearmMeters = 5.0;

        /// <summary>On a yard or station track, the least time between two start signals, whichever way (#248).</summary>
        public const double YardStartGapSeconds = 45.0;

        /// <summary>On a yard or station track, how long one crossing stays sounded while shunting back and forth over it (#248).</summary>
        public const double YardCrossingRepeatCooldownSeconds = 120.0;

        private const double MaxTickSeconds = 2.0;

        private const int RecentCrossingsCapacity = 8;

        private readonly int[] recentCrossingIds = new int[RecentCrossingsCapacity];
        private readonly double[] recentCrossingAt = new double[RecentCrossingsCapacity];
        private int recentCrossingNext;

        private bool initialized;
        private bool wasStanding;
        private double standingSince = double.NaN;
        private bool armedStop;
        private bool? lastStartForward;
        private double lastStartAt = double.NegativeInfinity;
        private string lastAnnouncedStation;
        private double leftStationAt = double.NaN;
        private double leftStationRun;
        private double lastTickAt = double.NaN;
        // Where the train is along its own line (signed, from the speed toward end A) and where it was at the last start signal.
        private double travel;
        private double travelAtStart = double.NaN;
        private bool movedSinceStart = true;

        public WhistleDirector()
        {
            Reset();
        }

        public void Reset()
        {
            initialized = false;
            wasStanding = false;
            standingSince = double.NaN;
            armedStop = false;
            lastStartForward = null;
            lastStartAt = double.NegativeInfinity;
            lastAnnouncedStation = null;
            leftStationAt = double.NaN;
            lastTickAt = double.NaN;
            travel = 0;
            travelAtStart = double.NaN;
            movedSinceStart = true;
            recentCrossingNext = 0;
            for (var i = 0; i < RecentCrossingsCapacity; i++)
            {
                recentCrossingIds[i] = -1;
                recentCrossingAt[i] = double.NegativeInfinity;
            }
        }

        public DrivingSignal? Update(in WhistleContext ctx)
        {
            if (!ctx.Active)
            {
                Reset();
                return null;
            }

            var absSpeed = Math.Abs(ctx.Speed);
            if (!initialized)
            {
                initialized = true;
                wasStanding = absSpeed < StandSpeed;
                standingSince = wasStanding ? ctx.Now : double.NaN;
                armedStop = absSpeed >= ArmStopSpeed;
                if (ctx.OnYardTrack && !string.IsNullOrEmpty(ctx.CurrentStation))
                    lastAnnouncedStation = ctx.CurrentStation;
            }

            // Where the train has got to: signed, so creeping back and forth at a stall nets out.
            if (!double.IsNaN(lastTickAt))
            {
                var dt = ctx.Now - lastTickAt;
                if (dt > 0)
                {
                    travel += ctx.Speed * Math.Min(dt, MaxTickSeconds);
                    leftStationRun += absSpeed * Math.Min(dt, MaxTickSeconds);
                }
            }
            lastTickAt = ctx.Now;
            if (!movedSinceStart && Math.Abs(travel - travelAtStart) >= StartRearmMeters)
                movedSinceStart = true;

            // Track standing settlement and stop arming.
            if (absSpeed >= ArmStopSpeed)
                armedStop = true;

            if (absSpeed < StandSpeed)
            {
                if (double.IsNaN(standingSince))
                    standingSince = ctx.Now;
                else if (ctx.Now - standingSince >= StandSettleSeconds)
                    wasStanding = true;
            }
            else
            {
                standingSince = double.NaN;
            }

            // Track station presence so shunting inside a yard never blows station approach,
            // and leaving a station onto the main line eventually re-arms it for a return trip.
            if (ctx.OnYardTrack && !string.IsNullOrEmpty(ctx.CurrentStation))
            {
                lastAnnouncedStation = ctx.CurrentStation;
                leftStationAt = double.NaN;
            }
            else if (lastAnnouncedStation != null)
            {
                if (double.IsNaN(leftStationAt))
                {
                    leftStationAt = ctx.Now;
                    leftStationRun = 0;
                }
                else if (ctx.Now - leftStationAt >= StationRearmMainlineSeconds
                    && leftStationRun >= StationRearmMeters
                    && (!ctx.HasStationAhead || !string.Equals(ctx.StationAhead, lastAnnouncedStation, StringComparison.Ordinal)))
                {
                    lastAnnouncedStation = null;
                    leftStationAt = double.NaN;
                }
            }

            // 1. Road crossing (highest priority: safety).
            if (ctx.HasCrossingAhead && absSpeed >= 1.0 && ctx.CrossingDistance >= 5.0
                && ctx.CrossingDistance < ctx.ToStop - 5.0)
            {
                var lead = Clamp(absSpeed * 9.5, 60.0, 240.0);
                var cooldown = ctx.OnYardTrack ? YardCrossingRepeatCooldownSeconds : CrossingRepeatCooldownSeconds;
                if (ctx.CrossingDistance <= lead && !WasCrossingRecentlySounded(ctx.CrossingId, ctx.Now, cooldown))
                {
                    RememberCrossing(ctx.CrossingId, ctx.Now);
                    return DrivingSignal.Crossing;
                }
            }

            // 2. Stopping (once per stop, after moving at speed); not on a yard or
            // station track, where it would add a blast to every shunting move (#248).
            if (armedStop && ctx.Stopping && absSpeed <= StopBlowSpeed)
            {
                armedStop = false;
                if (!ctx.OnYardTrack)
                    return DrivingSignal.Stop;
            }

            // 3. Starting off forward (two long) or backing up (three short).
            if (wasStanding && ctx.Starting && absSpeed < 1.0)
            {
                // Once per start: the same direction sounds again only after the
                // train has really moved, so a start that stalls or slips doesn't
                // repeat; in a yard, starts are spaced whichever way they go (#248).
                var directionChanged = lastStartForward.HasValue && lastStartForward.Value != ctx.MovingForward;
                var sinceLast = ctx.Now - lastStartAt;
                var allowed = directionChanged || (movedSinceStart && sinceLast >= StartCooldownSeconds);
                if (ctx.OnYardTrack && sinceLast < YardStartGapSeconds)
                    allowed = false;
                if (allowed)
                {
                    wasStanding = false;
                    standingSince = double.NaN;
                    armedStop = false;
                    lastStartForward = ctx.MovingForward;
                    lastStartAt = ctx.Now;
                    travelAtStart = travel;
                    movedSinceStart = false;
                    return ctx.MovingForward ? DrivingSignal.ForwardStart : DrivingSignal.BackStart;
                }
                wasStanding = false;
            }

            // 4. Approaching a station or yard from the main line (one long).
            if (!ctx.OnYardTrack && ctx.HasStationAhead && !string.IsNullOrEmpty(ctx.StationAhead)
                && absSpeed >= 2.0 && ctx.StationDistance >= 10.0 && ctx.StationDistance <= ctx.ToStop)
            {
                var lead = Clamp(absSpeed * 12.0, 120.0, 350.0);
                if (ctx.StationDistance <= lead && !string.Equals(ctx.StationAhead, lastAnnouncedStation, StringComparison.Ordinal))
                {
                    lastAnnouncedStation = ctx.StationAhead;
                    leftStationAt = double.NaN;
                    return DrivingSignal.Station;
                }
            }

            return null;
        }

        private bool WasCrossingRecentlySounded(int crossingId, double now, double cooldown)
        {
            for (var i = 0; i < RecentCrossingsCapacity; i++)
            {
                if (recentCrossingIds[i] == crossingId && now - recentCrossingAt[i] < cooldown)
                    return true;
            }
            return false;
        }

        private void RememberCrossing(int crossingId, double now)
        {
            for (var i = 0; i < RecentCrossingsCapacity; i++)
            {
                if (recentCrossingIds[i] == crossingId)
                {
                    recentCrossingAt[i] = now;
                    return;
                }
            }
            recentCrossingIds[recentCrossingNext] = crossingId;
            recentCrossingAt[recentCrossingNext] = now;
            recentCrossingNext = (recentCrossingNext + 1) % RecentCrossingsCapacity;
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
