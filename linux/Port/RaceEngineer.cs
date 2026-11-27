using System;
using System.Collections.Generic;

namespace CrewChiefV4.Linux
{
    /// <summary>What the driver can ask for, since speech recognition is not ported.</summary>
    public enum EngineerReport
    {
        Gap,
        Fuel,
        Tyres,
        SessionTime,
    }

    /// <summary>
    /// Plays a list of clip folders in order and reports what was said. Urgent messages
    /// (the spotter) jump the audio queue and cut off whatever is playing.
    /// Returns whether any audio was produced.
    /// </summary>
    public delegate bool EngineerSpeak(IReadOnlyList<string> clips, string description, bool urgent);

    /// <summary>
    /// Crew Chief's engineer for the port: an event loop over the shared telemetry stream.
    ///
    /// Upstream's full event system (hundreds of events, rules, opponent tracking) is not
    /// ported, so this covers what the telemetry itself can support: lap times with real
    /// numbers, gaps, fuel range, tyre temperatures, flags, penalties, position and the
    /// run to the flag. It also answers on demand, because the voice commands the Windows
    /// app listens for are not ported.
    /// </summary>
    public sealed class RaceEngineer
    {
        private const double GapCallIntervalSeconds = 30;
        private const double GapRepeatWindowSeconds = 60;
        private const double GapChangeToSpeakSeconds = 0.4;
        private const double MinimumQuietSeconds = 6;
        private const double MinimumRepeatSeconds = 20;
        private const double ColdTyreCelsius = 60;
        private const double HotTyreCelsius = 112;
        private const double TyreWarningResetCelsius = 102;

        /// <summary>Under this much range the tank itself is the problem ("running on fumes").</summary>
        private const double FuelFumesLaps = 1.0;

        private readonly EngineerSpeak speak;
        private readonly Spotter spotter;
        private readonly List<(uint Lap, float Fuel)> fuelSamples = new();
        private readonly List<double> recentLaps = new();
        private readonly sbyte[] sectorFlagState = { -1, -1, -1 };

        private TelemetrySnapshot lastSnapshot;
        private sbyte lastYellowFlag = -1;
        private byte lastGamePhase;
        private bool finishedSpoken;
        private double bestSector1Seconds;
        private double bestSector2Seconds;
        private bool frontTyresWorn;
        private bool rearTyresWorn;
        private uint lastPosition;
        private uint pendingPosition;
        private int pendingPositionFrames;
        private uint lastLapNumber;
        private bool haveLapBaseline;
        private bool greenSpoken;
        private bool sessionAnnounced;
        private bool twoToGo;
        private bool lastLap;
        private bool haveBestLap;
        private double bestLapSeconds;
        private int lastFlag;
        private int lastPenalties = -1;
        private DateTime lastPositionAt = DateTime.MinValue;
        private DateTime lastSpokeAt = DateTime.MinValue;
        private DateTime lastGapAt = DateTime.MinValue;
        private DateTime lastTyreWarningAt = DateTime.MinValue;
        private double lastReportedGapAhead = -1;
        private double lastReportedGapBehind = -1;
        private double lastSessionTime;
        private bool halfDistanceSpoken;
        private bool coldTyresSpoken;
        private bool frontTyresHot;
        private bool rearTyresHot;
        private bool fuelTightSpoken;
        private bool fuelFumesSpoken;
        private bool halfDistanceFuelChecked;
        private double estimatedLapTime;
        private string lastSessionKey;
        private string lastMessageKey;
        private DateTime lastMessageAt = DateTime.MinValue;

        /// <param name="speak">Plays clip folders in order and reports them.</param>
        public RaceEngineer(EngineerSpeak speak)
        {
            this.speak = speak ?? throw new ArgumentNullException(nameof(speak));
            // A spotter call is useless if it waits behind a fuel report.
            this.spotter = new Spotter((clips, description) => Say(clips, description, urgent: true));
        }

        public void OnSnapshot(TelemetrySnapshot snapshot)
        {
            if (snapshot == null || snapshot.Frames < 2)
            {
                return;
            }

            lastSnapshot = snapshot;
            var racing = snapshot.SessionLabel == "race";
            var (lapStarted, firstLapFrame) = TrackSession(snapshot);
            TrackFuel(snapshot);

            // Practice and qualifying are announced as soon as telemetry arrives, so a
            // silent car in the garage still proves the engineer is reading the game.
            if (!sessionAnnounced && snapshot.SessionLabel is "practice" or "qualify")
            {
                // Wait for a recognised label: the first frames of a session carry "—".
                sessionAnnounced = true;
                Say(new[] { "lap_counter/ok_youre_in" }, $"{snapshot.SessionLabel} running");
            }

            // The session label only becomes "race" once the game is in a race session;
            // waiting for movement (or a completed lap when joining late) avoids talking
            // over the grid before the start.
            if (!greenSpoken && (snapshot.SpeedKmh > 10 || snapshot.Lap > 0))
            {
                greenSpoken = true;
                if (racing)
                {
                    Say(new[] { "lap_counter/green_green_green" }, "green flag");
                }
            }

            if (lapStarted)
            {
                AnnounceLap(snapshot);
            }

            if (snapshot.Flag != lastFlag)
            {
                lastFlag = snapshot.Flag;
                if (snapshot.Flag == 6)
                {
                    Say(new[] { "flags/blue_flag" }, "blue flag");
                }
            }

            if (snapshot.Penalties != lastPenalties)
            {
                if (snapshot.Penalties > lastPenalties && lastPenalties >= 0)
                {
                    Say(new[] { "penalties/you_have_a_penalty" }, $"penalty received ({snapshot.Penalties} outstanding)");
                }
                else if (snapshot.Penalties == 0 && lastPenalties > 0)
                {
                    Say(new[] { "penalties/penalty_served" }, "penalty served");
                }
                lastPenalties = snapshot.Penalties;
            }

            TrackPosition(snapshot, racing);
            CheckCountdown(snapshot, racing, lapStarted, firstLapFrame);
            CheckTyres(snapshot);
            CheckSessionTime(snapshot, racing, lapStarted, firstLapFrame);
            CheckFuel(snapshot, racing);
            CheckFlags(snapshot);
            MaybeReportGap(snapshot, racing);
            // Last: the spotter's geometry is cheap and its calls are time-critical.
            spotter.OnFrame(snapshot);
        }

        /// <summary>
        /// Answers one of the driver's buttons. The Windows app gets these from voice
        /// commands; without speech recognition the window's buttons are the way to ask.
        /// </summary>
        public void Report(EngineerReport report, DateTime now)
        {
            var snapshot = lastSnapshot;
            if (snapshot == null)
            {
                Say(new[] { "voice/acknowledge/radio_check" }, "asked for a report before any telemetry arrived", force: true);
                return;
            }

            switch (report)
            {
                case EngineerReport.Gap:
                    ReportGapNow(snapshot);
                    break;
                case EngineerReport.Fuel:
                    ReportFuelNow(snapshot);
                    break;
                case EngineerReport.Tyres:
                    ReportTyresNow(snapshot);
                    break;
                case EngineerReport.SessionTime:
                    ReportSessionTimeNow(snapshot);
                    break;
            }
        }

        public void Report(EngineerReport report) => Report(report, DateTime.Now);

        /// <summary>
        /// Detects a new session and clears the per-session state. Without this a second
        /// race never gets its two-to-go, last-lap, half-distance or fuel calls, because
        /// every one of those flags was left set by the race before it.
        /// </summary>
        /// <returns>Whether the player has just started a lap, and whether this is the
        /// first lap value seen in the session (so a mid-race join can still be told).</returns>
        private (bool LapStarted, bool FirstLapFrame) TrackSession(TelemetrySnapshot snapshot)
        {
            var label = snapshot.SessionLabel is "practice" or "qualify" or "race" or "test day" or "warmup"
                ? snapshot.SessionLabel
                : null;
            // A restart keeps the label; the lap counter going backwards is what gives it away.
            var restart = snapshot.Lap > 0 && lastLapNumber > 0 && snapshot.Lap + 2 < lastLapNumber;
            if (label != null && lastSessionKey != null && (label != lastSessionKey || restart))
            {
                ResetSessionState();
            }
            if (label != null)
            {
                lastSessionKey = label;
            }

            var firstLapFrame = snapshot.Lap > 0 && !haveLapBaseline;
            // A jump of more than a couple of laps is a rewind, a menu or a new session,
            // not a lap the driver completed; announcing a lap time for it would be wrong.
            var lapStarted = lastLapNumber > 0 && snapshot.Lap > lastLapNumber
                && snapshot.Lap - lastLapNumber <= 3;
            if (snapshot.Lap > 0)
            {
                haveLapBaseline = true;
                lastLapNumber = snapshot.Lap;
            }
            return (lapStarted, firstLapFrame);
        }

        private void ResetSessionState()
        {
            fuelSamples.Clear();
            recentLaps.Clear();
            estimatedLapTime = 0;
            haveBestLap = false;
            bestLapSeconds = 0;
            bestSector1Seconds = 0;
            bestSector2Seconds = 0;
            finishedSpoken = false;
            frontTyresWorn = false;
            rearTyresWorn = false;
            lastPosition = 0;
            pendingPosition = 0;
            pendingPositionFrames = 0;
            lastLapNumber = 0;
            haveLapBaseline = false;
            greenSpoken = false;
            sessionAnnounced = false;
            twoToGo = false;
            lastLap = false;
            lastPositionAt = DateTime.MinValue;
            lastGapAt = DateTime.MinValue;
            lastReportedGapAhead = -1;
            lastReportedGapBehind = -1;
            lastSessionTime = 0;
            halfDistanceSpoken = false;
            coldTyresSpoken = false;
            frontTyresHot = false;
            rearTyresHot = false;
            fuelTightSpoken = false;
            fuelFumesSpoken = false;
            halfDistanceFuelChecked = false;
            lastTyreWarningAt = DateTime.MinValue;
        }

        /// <summary>
        /// A completed lap is the most frequent race event, and the only one that needs no
        /// opponents: it is what makes the engineer speak through a whole session. Now it
        /// says the time too, which is what the driver actually wants to hear.
        /// </summary>
        private void AnnounceLap(TelemetrySnapshot snapshot)
        {
            var lapTime = snapshot.LastLapTimeSeconds;
            if (lapTime < 20 || lapTime > 1200)
            {
                return;
            }

            // Keep the sector bests current on every lap, not only on laps that improve
            // the overall time, so a strong sector pair is noticed on the lap it happens.
            var sectorsFastest = UpdateSectorBests(snapshot);

            recentLaps.Add(lapTime);
            while (recentLaps.Count > 3)
            {
                recentLaps.RemoveAt(0);
            }
            var total = 0.0;
            foreach (var lap in recentLaps)
            {
                total += lap;
            }
            estimatedLapTime = total / recentLaps.Count;

            var clips = NumberReader.LapTime(lapTime);
            if (!haveBestLap)
            {
                haveBestLap = true;
                bestLapSeconds = lapTime;
                clips.Add("lap_times/setting_current_race_pace");
                Say(clips, $"first lap {lapTime:0.000} s");
                return;
            }

            var delta = lapTime - bestLapSeconds;
            string description;
            if (delta < -0.02)
            {
                bestLapSeconds = lapTime;
                clips.Add("lap_times/personal_best");
                if (sectorsFastest)
                {
                    clips.Add("lap_times/sector1_and_2_fastest");
                }
                if (snapshot.SessionLabel == "race" && IsFastestInRace(snapshot, lapTime))
                {
                    clips.Add("lap_times/best_lap_in_race");
                }
                description = $"new best lap {lapTime:0.000} s ({-delta:0.0} s faster)" +
                              (sectorsFastest ? ", sectors 1 and 2 also fastest" : string.Empty);
            }
            else if (delta < 0.1)
            {
                clips.Add("lap_times/less_than_a_tenth_off_self_pace");
                description = $"lap {lapTime:0.000} s, within a tenth of the best";
            }
            else if (delta <= 0.3)
            {
                clips.Add("lap_times/good_lap");
                description = $"lap {lapTime:0.000} s, close to the best";
            }
            else if (delta < 1.0)
            {
                clips.Add("lap_times/need_to_find_a_few_more_tenths");
                description = $"lap {lapTime:0.000} s, {delta:0.0} s off the best";
            }
            else
            {
                clips.Add("lap_times/off_the_self_pace");
                description = $"lap {lapTime:0.000} s, {delta:0.0} s off the best";
            }
            Say(clips, description);
        }

        /// <summary>
        /// Sectors 1 and 2 come from LMU's scoring buffer. Only comment when both are new
        /// personal bests: the point is to confirm a genuinely strong first two thirds of
        /// the lap, not to add another number to every lap call.
        /// </summary>
        private bool UpdateSectorBests(TelemetrySnapshot snapshot)
        {
            if (snapshot.LastSector1Seconds <= 0 || snapshot.LastSector2Seconds <= 0)
            {
                return false;
            }

            var haveBests = bestSector1Seconds > 0 && bestSector2Seconds > 0;
            var bothFastest = haveBests
                && snapshot.LastSector1Seconds <= bestSector1Seconds + 0.001
                && snapshot.LastSector2Seconds <= bestSector2Seconds + 0.001;

            bestSector1Seconds = bestSector1Seconds <= 0
                ? snapshot.LastSector1Seconds
                : Math.Min(bestSector1Seconds, snapshot.LastSector1Seconds);
            bestSector2Seconds = bestSector2Seconds <= 0
                ? snapshot.LastSector2Seconds
                : Math.Min(bestSector2Seconds, snapshot.LastSector2Seconds);
            return bothFastest;
        }

        private static bool IsFastestInRace(TelemetrySnapshot snapshot, double lapTime)
        {
            if (snapshot.Opponents == null)
            {
                return false;
            }
            var haveOpponentTime = false;
            foreach (var opponent in snapshot.Opponents)
            {
                if (opponent.BestLapTimeSeconds > 1)
                {
                    haveOpponentTime = true;
                    if (opponent.BestLapTimeSeconds < lapTime - 0.001)
                    {
                        return false;
                    }
                }
            }
            return haveOpponentTime;
        }

        /// <summary>
        /// Position calls, only for a change that has settled. The order twitches while
        /// cars are side by side, and announcing both halves of the twitch is the
        /// "P5 … P4 … P5" repetition drivers hear in traffic. Practice and qualifying
        /// re-order constantly too, so only races are worth talking about.
        /// </summary>
        private void TrackPosition(TelemetrySnapshot snapshot, bool racing)
        {
            if (snapshot.Position == 0)
            {
                return;
            }

            if (snapshot.Position != pendingPosition)
            {
                pendingPosition = snapshot.Position;
                pendingPositionFrames = 1;
            }
            else if (pendingPositionFrames < 3)
            {
                pendingPositionFrames++;
            }

            if (pendingPositionFrames < 3 || pendingPosition == lastPosition)
            {
                return;
            }

            var previous = lastPosition;
            lastPosition = pendingPosition;
            if (previous == 0 || !racing || snapshot.InPits || snapshot.Lap <= 1)
            {
                return;
            }
            if ((snapshot.ReceivedAt - lastPositionAt).TotalSeconds < 8)
            {
                return;
            }

            lastPositionAt = snapshot.ReceivedAt;
            var gained = lastPosition < previous;
            Say(new[] { $"position/p{Math.Min(lastPosition, 56)}" },
                gained
                    ? $"P{lastPosition}, up from P{previous}"
                    : $"P{lastPosition}, down from P{previous}");
        }

        /// <summary>Two to go, the last lap and half distance in a lap-limited race.</summary>
        private void CheckCountdown(TelemetrySnapshot snapshot, bool racing, bool lapStarted, bool firstLapFrame)
        {
            if (!racing || snapshot.MaxLaps <= 0 || snapshot.Lap == 0)
            {
                return;
            }

            // The player's own lap count, never the leader's. A lap-limited race ends when
            // the leader takes the flag, so a lapped car is not on its final lap at the
            // same moment, and "this is your last lap" must not be said before it is true.
            var remaining = snapshot.MaxLaps - (int)snapshot.Lap;
            if (remaining <= 0)
            {
                return;
            }

            // Calls belong to the start of a lap, which is the only moment the countdown
            // actually changes; the first lap value after connecting counts as well, so a
            // driver who joins on the last lap still hears it.
            var atLapStart = lapStarted || firstLapFrame;
            if (remaining == 2 && !twoToGo && atLapStart)
            {
                twoToGo = true;
                Say(new[] { "lap_counter/two_to_go" }, "two laps to go");
            }
            else if (remaining == 1 && !lastLap && atLapStart)
            {
                lastLap = true;
                Say(new[] { "race_time/this_is_the_last_lap" }, "this is the last lap");
            }

            if (!halfDistanceSpoken && snapshot.Lap >= (uint)Math.Ceiling(snapshot.MaxLaps / 2.0))
            {
                halfDistanceSpoken = true;
                Say(new[] { "race_time/half_way" }, "half distance");
            }
        }

        /// <summary>Full-course yellow, local sector yellows and the chequered flag.</summary>
        private void CheckFlags(TelemetrySnapshot snapshot)
        {
            if (snapshot.YellowFlagState != lastYellowFlag)
            {
                var wasYellow = IsYellow(lastYellowFlag);
                var isYellow = IsYellow(snapshot.YellowFlagState);
                if (!wasYellow && isYellow)
                {
                    Say(new[] { "flags/yellow_flag" }, "yellow flag");
                }
                else if (wasYellow && !isYellow)
                {
                    Say(new[] { "flags/fc_yellow_green_flag" }, "green flag, yellow over");
                }
                lastYellowFlag = snapshot.YellowFlagState;
            }

            // rF2/LMU local sector yellows are a 1 for pending. LMU also reports other bit
            // patterns in this field, so anything else is ignored rather than guessed at.
            if (snapshot.SectorFlags != null && snapshot.SectorFlags.Length >= 3)
            {
                for (var sector = 0; sector < 3; sector++)
                {
                    var flag = snapshot.SectorFlags[sector];
                    if (flag == 1 && sectorFlagState[sector] != 1)
                    {
                        Say(new[] { $"flags/yellow_flag_sector_{sector + 1}" }, $"yellow flag sector {sector + 1}");
                    }
                    sectorFlagState[sector] = flag;
                }
            }

            if (snapshot.GamePhase != lastGamePhase)
            {
                if (snapshot.GamePhase == 6 && lastGamePhase != 6)
                {
                    Say(new[] { "flags/fc_yellow_start" }, "full course yellow");
                }
                lastGamePhase = snapshot.GamePhase;
            }

            if (snapshot.Finished && !finishedSpoken)
            {
                finishedSpoken = true;
                var clip = snapshot.Position == 1
                    ? "lap_counter/won_race"
                    : snapshot.Position is >= 2 and <= 3
                        ? "lap_counter/podium_finish"
                        : "lap_counter/finished_race";
                Say(new[] { clip }, $"session finished, P{snapshot.Position}");
            }
        }

        private static bool IsYellow(sbyte state) => state is 1 or 2 or 3 or 5;

        private void MaybeReportGap(TelemetrySnapshot snapshot, bool racing)
        {
            if (!racing || snapshot.InPits || snapshot.SpeedKmh < 40)
            {
                return;
            }
            if ((snapshot.ReceivedAt - lastGapAt).TotalSeconds < GapCallIntervalSeconds)
            {
                return;
            }
            if (QuietFor(snapshot.ReceivedAt) < MinimumQuietSeconds)
            {
                return;
            }

            var ahead = snapshot.Position > 1 || snapshot.GapAheadSeconds > 0;
            var gap = ahead ? snapshot.GapAheadSeconds : snapshot.GapBehindSeconds;
            if (gap <= 0 && snapshot.Position > 1)
            {
                // No gap to the car ahead (lapped traffic, or the game has not computed
                // it), so say something about the car behind instead.
                ahead = false;
                gap = snapshot.GapBehindSeconds;
            }
            if (gap <= 0)
            {
                return;
            }

            // Repeating a number the driver has just heard is noise. Only say it again
            // when the gap has actually moved, or after a full window of silence.
            var previous = ahead ? lastReportedGapAhead : lastReportedGapBehind;
            if (previous > 0 && Math.Abs(gap - previous) < GapChangeToSpeakSeconds
                && (snapshot.ReceivedAt - lastGapAt).TotalSeconds < GapRepeatWindowSeconds)
            {
                return;
            }

            lastGapAt = snapshot.ReceivedAt;
            SpeakGap(gap, ahead);
        }

        private void ReportGapNow(TelemetrySnapshot snapshot)
        {
            lastGapAt = snapshot.ReceivedAt;
            if (snapshot.Position > 1 && snapshot.GapAheadSeconds > 0)
            {
                SpeakGap(snapshot.GapAheadSeconds, ahead: true, force: true);
            }
            else if (snapshot.GapBehindSeconds > 0)
            {
                SpeakGap(snapshot.GapBehindSeconds, ahead: false, force: true);
            }
            else if (snapshot.GapAheadSeconds > 0)
            {
                SpeakGap(snapshot.GapAheadSeconds, ahead: true, force: true);
            }
            else
            {
                Say(new[] { "acknowledge/no_data" }, "no gap data from the game yet", force: true);
            }
        }

        private void SpeakGap(double gap, bool ahead, bool force = false)
        {
            var previous = ahead ? lastReportedGapAhead : lastReportedGapBehind;
            string trend = null;
            if (previous > 0 && Math.Abs(gap - previous) >= GapChangeToSpeakSeconds)
            {
                var increasing = gap > previous;
                trend = ahead
                    ? (increasing ? "timings/gap_in_front_increasing" : "timings/gap_in_front_decreasing")
                    : (increasing ? "timings/gap_behind_increasing" : "timings/gap_behind_decreasing");
            }

            // A trend clip is the lead-in, not an aside: every one of them ends with "the
            // gap is now" (or "it's now about", "has increased to"), so the number has to
            // follow it. Playing the plain lead-in and then the trend said "the gap in
            // front is now" with a time and then "the gap in front is increasing, the gap
            // is now" with no time at all.
            var clips = new List<string>
            {
                trend ?? (ahead ? "timings/gap_in_front_is_now" : "timings/gap_behind_is_now"),
            };
            clips.AddRange(NumberReader.Seconds(gap));

            if (ahead)
            {
                lastReportedGapAhead = gap;
            }
            else
            {
                lastReportedGapBehind = gap;
            }

            var description = $"{gap:0.0} s {(ahead ? "ahead" : "behind")}" +
                              (trend == null ? string.Empty : IncreasingText(trend));
            Say(clips, description, force: force);
        }

        private static string IncreasingText(string trend) =>
            trend.EndsWith("increasing", StringComparison.Ordinal) ? ", gap increasing" : ", gap decreasing";

        private void TrackFuel(TelemetrySnapshot snapshot)
        {
            if (snapshot.FuelLitres <= 0 || snapshot.Lap == 0)
            {
                return;
            }

            // Sample at the first frame of each lap, so every sample is taken at roughly
            // the same point on the lap and the difference is one lap's consumption.
            if (fuelSamples.Count == 0 || fuelSamples[^1].Lap != snapshot.Lap)
            {
                fuelSamples.Add((snapshot.Lap, snapshot.FuelLitres));
                while (fuelSamples.Count > 6)
                {
                    fuelSamples.RemoveAt(0);
                }
            }
        }

        /// <summary>Litres burned per lap, or 0 until two lap samples exist (or after a pit stop).</summary>
        private double FuelPerLap()
        {
            if (fuelSamples.Count < 2)
            {
                return 0;
            }
            var first = fuelSamples[0];
            var last = fuelSamples[^1];
            var laps = (double)last.Lap - first.Lap;
            var burnt = first.Fuel - last.Fuel;
            if (laps < 1 || burnt <= 0)
            {
                // Refuelling resets the average instead of reporting a negative rate.
                if (burnt < 0)
                {
                    fuelSamples.Clear();
                }
                return 0;
            }
            var perLap = burnt / laps;
            return perLap is > 0.2 and < 30 ? perLap : 0;
        }

        private void CheckFuel(TelemetrySnapshot snapshot, bool racing)
        {
            if (!racing || snapshot.Lap == 0 || snapshot.InPits)
            {
                return;
            }
            var perLap = FuelPerLap();
            if (perLap <= 0)
            {
                return;
            }

            var litres = snapshot.FuelLitres;
            var lapsOfFuel = litres / perLap;
            var lapsRemaining = LapsRemainingInRace(snapshot);

            // Fumes is about range, not about how full the tank is. Two laps of fuel in a
            // small tank is well under 15 % of it, and the percentage rule called that
            // "running on fumes" while the driver still had enough to finish the last lap.
            if (lapsOfFuel < FuelFumesLaps)
            {
                if (!fuelFumesSpoken)
                {
                    fuelFumesSpoken = true;
                    Say(new[] { "fuel/about_to_run_out" },
                        $"running out of fuel ({lapsOfFuel:0.0} laps left in the tank)");
                }
            }
            else if (lapsOfFuel >= FuelFumesLaps + 1)
            {
                fuelFumesSpoken = false;
            }

            var tight = lapsRemaining > 0 && lapsOfFuel < lapsRemaining;
            // While the tank is under a lap the fumes call says it better than "you might
            // make it to the end"; the two together contradicted each other.
            if (tight && !fuelTightSpoken && !fuelFumesSpoken)
            {
                fuelTightSpoken = true;
                SayFuel(perLap, lapsOfFuel, lapsRemaining, tight: true, litres);
                return;
            }
            if (!tight && lapsRemaining > 0 && lapsOfFuel >= lapsRemaining + 1)
            {
                fuelTightSpoken = false;
            }

            if (!halfDistanceFuelChecked && snapshot.MaxLaps > 0 && lapsRemaining > 0
                && snapshot.Lap >= (uint)Math.Ceiling(snapshot.MaxLaps / 2.0))
            {
                halfDistanceFuelChecked = true;
                SayFuel(perLap, lapsOfFuel, lapsRemaining, tight, litres);
            }
        }

        /// <summary>
        /// Laps the race still has to run. In a lap-limited race this is measured against
        /// the leader, as upstream does: the flag falls when the leader finishes, so a
        /// lapped car must not carry fuel for laps it will never complete. The player's own
        /// countdown (two to go, last lap) stays on the player's lap counter.
        /// </summary>
        private int LapsRemainingInRace(TelemetrySnapshot snapshot)
        {
            if (snapshot.MaxLaps > 0)
            {
                var leaderLaps = (int)snapshot.Lap;
                if (snapshot.Opponents != null)
                {
                    foreach (var opponent in snapshot.Opponents)
                    {
                        leaderLaps = Math.Max(leaderLaps, (int)opponent.Laps);
                    }
                }
                return Math.Max(0, snapshot.MaxLaps - leaderLaps);
            }
            if (snapshot.SessionTimeRemaining > 0 && estimatedLapTime > 0)
            {
                return (int)Math.Ceiling(snapshot.SessionTimeRemaining / estimatedLapTime);
            }
            return 0;
        }

        private void SayFuel(double perLap, double lapsOfFuel, int lapsRemaining, bool tight,
            double fuelLitres, bool force = false)
        {
            var clips = new List<string>
            {
                tight ? "fuel/fuel_will_be_tight" : "fuel/fuel_should_be_ok",
            };
            clips.AddRange(NumberReader.OneDecimal(perLap));
            clips.Add("fuel/litres_per_lap");

            // "laps of fuel remaining" is the tank's range. This used to be given the laps
            // left in the race, so a driver with a comfortable tank was told three laps of
            // fuel remaining when the race itself had three laps to run.
            var range = Math.Max(0, (int)Math.Floor(lapsOfFuel));
            clips.AddRange(NumberReader.Integer(range));
            clips.Add("fuel/laps_remaining");

            var need = lapsRemaining > 0 ? (int)Math.Ceiling(perLap * lapsRemaining - fuelLitres) : 0;
            if (tight && need > 0)
            {
                clips.AddRange(NumberReader.Integer(need));
                clips.Add("fuel/litres_to_get_to_the_end");
            }
            Say(clips, $"{(tight ? "fuel tight" : "fuel ok")}: {perLap:0.0} l/lap, " +
                       $"{range} lap{(range == 1 ? string.Empty : "s")} of fuel, " +
                       $"{lapsRemaining} lap{(lapsRemaining == 1 ? string.Empty : "s")} of the race left" +
                       (need > 0 ? $", {need} l short" : string.Empty), force: force);
        }

        private void ReportFuelNow(TelemetrySnapshot snapshot)
        {
            var perLap = FuelPerLap();
            if (perLap <= 0)
            {
                Say(new[] { "fuel/not_enough_laps_for_average" }, "not enough laps for a fuel average yet", force: true);
                return;
            }
            var lapsRemaining = LapsRemainingInRace(snapshot);
            var lapsOfFuel = snapshot.FuelLitres / perLap;
            SayFuel(perLap, lapsOfFuel, lapsRemaining,
                lapsRemaining > 0 && lapsOfFuel < lapsRemaining, snapshot.FuelLitres, force: true);
        }

        private void CheckTyres(TelemetrySnapshot snapshot)
        {
            if (snapshot.TyreCelsius == null || snapshot.TyreCelsius.Length < 4 || snapshot.InPits)
            {
                return;
            }

            var front = TelemetryFormat.AverageFront(snapshot.TyreCelsius);
            var rear = TelemetryFormat.AverageRear(snapshot.TyreCelsius);

            // The out-lap warning: cold tyres are only worth mentioning while moving, and
            // once per session.
            if (!coldTyresSpoken && snapshot.SpeedKmh > 20 && front < ColdTyreCelsius && rear < ColdTyreCelsius)
            {
                coldTyresSpoken = true;
                Say(new[] { "tyre_monitor/cold_tyres_all_round" },
                    $"tyres cold ({front:0}/{rear:0} °C)");
            }

            if ((snapshot.ReceivedAt - lastTyreWarningAt).TotalSeconds < 60)
            {
                return;
            }

            if (front >= HotTyreCelsius && !frontTyresHot)
            {
                frontTyresHot = true;
                lastTyreWarningAt = snapshot.ReceivedAt;
                Say(new[] { "tyre_monitor/cooking_front_tyres" }, $"front tyres hot ({front:0} °C)");
            }
            else if (rear >= HotTyreCelsius && !rearTyresHot)
            {
                rearTyresHot = true;
                lastTyreWarningAt = snapshot.ReceivedAt;
                Say(new[] { "tyre_monitor/cooking_rear_tyres" }, $"rear tyres hot ({rear:0} °C)");
            }
            if (front < TyreWarningResetCelsius)
            {
                frontTyresHot = false;
            }
            if (rear < TyreWarningResetCelsius)
            {
                rearTyresHot = false;
            }

            // Wear is the fraction of tread left in LMU, published as percent worn.
            if (snapshot.TyreWearPercent != null && snapshot.TyreWearPercent.Length >= 4)
            {
                var frontWear = (snapshot.TyreWearPercent[0] + snapshot.TyreWearPercent[1]) / 2f;
                var rearWear = (snapshot.TyreWearPercent[2] + snapshot.TyreWearPercent[3]) / 2f;
                if (frontWear >= 80 && rearWear >= 80 && !(frontTyresWorn && rearTyresWorn))
                {
                    frontTyresWorn = true;
                    rearTyresWorn = true;
                    Say(new[] { "tyre_monitor/worn_all_round" }, $"tyres worn ({frontWear:0}/{rearWear:0} %)");
                }
                else if (frontWear >= 80 && !frontTyresWorn)
                {
                    frontTyresWorn = true;
                    Say(new[] { "tyre_monitor/worn_fronts" }, $"front tyres worn ({frontWear:0} %)");
                }
                else if (rearWear >= 80 && !rearTyresWorn)
                {
                    rearTyresWorn = true;
                    Say(new[] { "tyre_monitor/worn_rears" }, $"rear tyres worn ({rearWear:0} %)");
                }
                if (frontWear < 70)
                {
                    frontTyresWorn = false;
                }
                if (rearWear < 70)
                {
                    rearTyresWorn = false;
                }
            }
        }

        private void ReportTyresNow(TelemetrySnapshot snapshot)
        {
            if (snapshot.TyreCelsius == null || snapshot.TyreCelsius.Length < 4)
            {
                Say(new[] { "acknowledge/no_data" }, "no tyre temperature data from the game", force: true);
                return;
            }

            var front = TelemetryFormat.AverageFront(snapshot.TyreCelsius);
            var rear = TelemetryFormat.AverageRear(snapshot.TyreCelsius);
            var clips = new List<string> { "tyre_monitor/average_front_inner_temps_are" };
            clips.AddRange(NumberReader.Integer((int)Math.Round(front)));
            clips.Add("conditions/celsius");
            clips.Add("tyre_monitor/average_rear_inner_temps_are");
            clips.AddRange(NumberReader.Integer((int)Math.Round(rear)));
            clips.Add("conditions/celsius");

            if (snapshot.TyreWearPercent != null && snapshot.TyreWearPercent.Length >= 4)
            {
                var frontWear = (snapshot.TyreWearPercent[0] + snapshot.TyreWearPercent[1]) / 2f;
                var rearWear = (snapshot.TyreWearPercent[2] + snapshot.TyreWearPercent[3]) / 2f;
                if (frontWear >= 60 && rearWear >= 60)
                {
                    clips.Add("tyre_monitor/worn_all_round");
                }
                else if (frontWear >= 60)
                {
                    clips.Add("tyre_monitor/worn_fronts");
                }
                else if (rearWear >= 60)
                {
                    clips.Add("tyre_monitor/worn_rears");
                }
            }
            Say(clips, $"tyres {front:0} °C front, {rear:0} °C rear" +
                       (snapshot.TyreWearPercent == null ? string.Empty
                           : $", wear {TelemetryFormat.Wear(snapshot.TyreWearPercent)}"), force: true);
        }

        private void CheckSessionTime(TelemetrySnapshot snapshot, bool racing, bool lapStarted, bool firstLapFrame)
        {
            var remaining = snapshot.SessionTimeRemaining;

            // Timed race: the clock cannot produce a lap countdown, so the last lap is when
            // the player starts a lap that cannot be followed by another one. Waiting for
            // the player's own lap line matters: announcing as soon as the clock dropped
            // below an average lap told drivers they were on their last lap while the
            // leader was, up to a whole lap before their own.
            if (racing && snapshot.MaxLaps == 0 && !lastLap && remaining > 0
                && (lapStarted || firstLapFrame) && snapshot.SpeedKmh > 20 && !snapshot.InPits)
            {
                // Their best lap is the fastest this lap could possibly be, so the call can
                // never come too early; the average covers a driver without one yet.
                var expectedLap = haveBestLap && bestLapSeconds > 0 ? bestLapSeconds : estimatedLapTime;
                if (expectedLap > 0 && remaining <= expectedLap)
                {
                    lastLap = true;
                    Say(new[] { "race_time/this_is_the_last_lap" }, "this is the last lap (time certain)");
                }
            }

            if (remaining <= 0)
            {
                return;
            }
            if (lastSessionTime <= 0 || remaining > lastSessionTime)
            {
                // First timed frame, or a new session: just record the baseline.
                lastSessionTime = remaining;
                return;
            }

            // A loading pause or menu can jump the clock across several marks at once;
            // announce only the tightest one it actually crossed (a 380 s to 95 s jump is
            // "one minute left", not "five minutes left").
            var crossed = 0.0;
            foreach (var threshold in new[] { 600.0, 300.0, 120.0, 60.0 })
            {
                if (lastSessionTime > threshold && remaining <= threshold)
                {
                    crossed = threshold;
                }
            }
            if (crossed > 0)
            {
                var clip = crossed switch
                {
                    600 => "race_time/ten_minutes_left",
                    300 => "race_time/five_minutes_left",
                    120 => "race_time/two_minutes_left",
                    _ => "race_time/one_minute_remaining",
                };
                Say(new[] { clip }, crossed == 60 ? "one minute left" : $"{(int)crossed / 60} minutes left");
            }
            lastSessionTime = remaining;
        }

        private void ReportSessionTimeNow(TelemetrySnapshot snapshot)
        {
            var remainingLaps = LapsRemainingInRace(snapshot);
            if (remainingLaps > 0 && snapshot.MaxLaps > 0)
            {
                var clips = NumberReader.Integer(remainingLaps);
                clips.Add("race_time/laps_remaining");
                Say(clips, $"{remainingLaps} lap{(remainingLaps == 1 ? string.Empty : "s")} remaining", force: true);
                return;
            }
            var seconds = snapshot.SessionTimeRemaining;
            if (seconds <= 0)
            {
                Say(new[] { "acknowledge/no_data" }, "no session time available", force: true);
                return;
            }
            if (seconds < 60)
            {
                Say(new[] { "race_time/less_than_one_minute" }, "less than one minute left", force: true);
                return;
            }
            var minutes = (int)Math.Ceiling(seconds / 60);
            var timeClips = NumberReader.Integer(minutes);
            timeClips.Add("race_time/remaining");
            Say(timeClips, $"{minutes} minutes remaining", force: true);
        }

        private double QuietFor(DateTime now) => (now - lastSpokeAt).TotalSeconds;

        // Clips live under the pack's voice/ folder; without this prefix every lookup
        // missed and the engineer stayed silent after the radio check.
        private void Say(IReadOnlyList<string> clips, string description, bool urgent = false, bool force = false)
        {
            // Snapshot time, not wall-clock: the throttles compare snapshot times, and
            // mixing the two clocks made a replay look like a long silence.
            var now = lastSnapshot != null ? lastSnapshot.ReceivedAt : DateTime.Now;

            // Saying the same thing again immediately is a repeat, not new information.
            // The spotter is exempt (a second "car left" is a second car) and so are the
            // on-demand reports, which the driver asked for.
            if (!urgent && !force)
            {
                var key = string.Join("|", clips);
                if (key == lastMessageKey && (now - lastMessageAt).TotalSeconds < MinimumRepeatSeconds)
                {
                    return;
                }
                lastMessageKey = key;
                lastMessageAt = now;
            }

            var folders = new List<string>(clips.Count);
            foreach (var clip in clips)
            {
                folders.Add(clip.StartsWith("voice/", StringComparison.Ordinal) ? clip : "voice/" + clip);
            }
            lastSpokeAt = now;
            speak(folders, description, urgent);
        }
    }
}
