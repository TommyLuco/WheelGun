using System;
using System.Collections.Generic;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Cars alongside, using the same geometry upstream's rF2/LMU spotter uses.
    ///
    /// Upstream wraps this logic in NoisyCartesianCoordinateSpotter, which is welded to its
    /// audio player, car-class settings and oval mode. The data path is the same though:
    /// the player's world position and heading, and every opponent's world position, both
    /// of which LMU exports in the telemetry and scoring buffers. The opponent is rotated
    /// into the player's frame; a car is alongside when it is within a car length
    /// longitudinally and more than a car width laterally, with hysteresis so a car that is
    /// already alongside is only called clear once it has properly gone.
    /// </summary>
    public sealed class Spotter
    {
        // LMU's field is GT3 and prototypes, which are longer and wider than the rF2 cars
        // upstream's 3.5 x 1.8 m default was tuned for. A short zone makes the spotter miss
        // the first part of an overlap, which reads as "the spotter is not working".
        private const float CarLength = 4.6f;
        private const float CarWidth = 2.0f;
        private const float CarBehindExtraLength = 0.6f;
        private const float GapNeededForClear = 0.8f;
        private const float TrackZone = 20f;
        private const float MinimumSpeedKmh = 18f;
        private static readonly TimeSpan ClearDelay = TimeSpan.FromMilliseconds(600);
        private static readonly TimeSpan StillThereInterval = TimeSpan.FromSeconds(3);

        private readonly Action<IReadOnlyList<string>, string> say;

        private bool overlapLeft;
        private bool overlapRight;
        private int leftRun;
        private int rightRun;
        private DateTime leftClearDue = DateTime.MaxValue;
        private DateTime rightClearDue = DateTime.MaxValue;
        private DateTime lastStillThereAt = DateTime.MinValue;
        private DateTime lastSpokeAt = DateTime.MinValue;

        public Spotter(Action<IReadOnlyList<string>, string> say)
        {
            this.say = say ?? throw new ArgumentNullException(nameof(say));
        }

        /// <summary>How many opponents are close enough to matter, and how many per side.</summary>
        public struct ProbeResult
        {
            public int Nearby;
            public int Left;
            public int Right;
        }

        /// <summary>
        /// Side classification without the stateful hysteresis, for diagnostics
        /// (`--lmu-dump`): 0 none, +1 left, -1 right.
        /// </summary>
        public static int SideOf(TelemetrySnapshot snapshot, OpponentSnapshot opponent, bool alreadyLeft, bool alreadyRight)
        {
            var rawX = opponent.WorldX - snapshot.PlayerWorldX;
            var rawZ = opponent.WorldZ - snapshot.PlayerWorldZ;
            if (Math.Abs(rawX) > TrackZone || Math.Abs(rawZ) > TrackZone)
            {
                return 0;
            }

            // Rotate the frame so the player's car points north: +Z is behind.
            var rotation = snapshot.PlayerRotationRadians;
            var alignedX = Math.Cos(rotation) * rawX + Math.Sin(rotation) * rawZ;
            var alignedZ = Math.Cos(rotation) * rawZ - Math.Sin(rotation) * rawX;
            if (Math.Abs(alignedX) >= TrackZone)
            {
                return 0;
            }

            var sideIsLeft = alignedX > 0;
            var alreadyAlongside = sideIsLeft ? alreadyLeft : alreadyRight;
            if (alreadyAlongside)
            {
                // Hold the call until the car has properly gone.
                return Math.Abs(alignedZ) < CarLength + GapNeededForClear ? (sideIsLeft ? 1 : -1) : 0;
            }

            var overlappingLongitudinally =
                (alignedZ < 0 && -alignedZ < CarLength) ||
                (alignedZ > 0 && alignedZ < CarLength + CarBehindExtraLength);
            return overlappingLongitudinally && Math.Abs(alignedX) > CarWidth ? (sideIsLeft ? 1 : -1) : 0;
        }

        /// <summary>What the spotter would see in this frame, regardless of speed or pits.</summary>
        public static ProbeResult Probe(TelemetrySnapshot snapshot)
        {
            var result = new ProbeResult();
            if (snapshot == null || !snapshot.HasWorldPosition || snapshot.Opponents == null)
            {
                return result;
            }

            foreach (var opponent in snapshot.Opponents)
            {
                if (!opponent.HasWorldPosition || opponent.InPits)
                {
                    continue;
                }
                var deltaX = Math.Abs(opponent.WorldX - snapshot.PlayerWorldX);
                var deltaZ = Math.Abs(opponent.WorldZ - snapshot.PlayerWorldZ);
                if (deltaX > TrackZone || deltaZ > TrackZone)
                {
                    continue;
                }
                result.Nearby++;
                var side = SideOf(snapshot, opponent, false, false);
                if (side > 0)
                {
                    result.Left++;
                }
                else if (side < 0)
                {
                    result.Right++;
                }
            }
            return result;
        }

        public void Reset()
        {
            overlapLeft = false;
            overlapRight = false;
            leftRun = 0;
            rightRun = 0;
            leftClearDue = DateTime.MaxValue;
            rightClearDue = DateTime.MaxValue;
            lastStillThereAt = DateTime.MinValue;
        }

        public void OnFrame(TelemetrySnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasWorldPosition
                || snapshot.Opponents == null || snapshot.Opponents.Length == 0
                || snapshot.InPits || snapshot.SpeedKmh < MinimumSpeedKmh)
            {
                // No useful geometry (garage, pit lane, stopped): drop the state silently
                // rather than talking about a clear track that was never reported.
                Reset();
                return;
            }

            var leftCount = 0;
            var rightCount = 0;
            foreach (var opponent in snapshot.Opponents)
            {
                if (!opponent.HasWorldPosition || opponent.InPits)
                {
                    continue;
                }

                var side = SideOf(snapshot, opponent, overlapLeft, overlapRight);
                if (side > 0)
                {
                    leftCount++;
                }
                else if (side < 0)
                {
                    rightCount++;
                }
            }

            var now = snapshot.ReceivedAt;
            leftRun = leftCount > 0 ? leftRun + 1 : 0;
            rightRun = rightCount > 0 ? rightRun + 1 : 0;

            // Require two consecutive frames for a new overlap: a car that is genuinely
            // alongside stays there for many frames at 30 Hz. Commit both sides before
            // announcing so two cars appearing together is "in the middle", not two calls.
            var newLeft = leftRun >= 2 && !overlapLeft;
            var newRight = rightRun >= 2 && !overlapRight;
            if (newLeft)
            {
                overlapLeft = true;
                leftClearDue = DateTime.MaxValue;
            }
            if (newRight)
            {
                overlapRight = true;
                rightClearDue = DateTime.MaxValue;
            }
            if (newLeft || newRight)
            {
                Announce(leftCount, rightCount, now);
            }

            if (leftRun == 0 && overlapLeft)
            {
                if (leftClearDue == DateTime.MaxValue)
                {
                    leftClearDue = now + ClearDelay;
                }
                else if (now >= leftClearDue)
                {
                    overlapLeft = false;
                    leftClearDue = DateTime.MaxValue;
                    AnnounceClear(now);
                }
            }
            else
            {
                leftClearDue = DateTime.MaxValue;
            }

            if (rightRun == 0 && overlapRight)
            {
                if (rightClearDue == DateTime.MaxValue)
                {
                    rightClearDue = now + ClearDelay;
                }
                else if (now >= rightClearDue)
                {
                    overlapRight = false;
                    rightClearDue = DateTime.MaxValue;
                    AnnounceClear(now);
                }
            }
            else
            {
                rightClearDue = DateTime.MaxValue;
            }

            if ((overlapLeft || overlapRight)
                && (now - lastStillThereAt).TotalSeconds >= StillThereInterval.TotalSeconds
                && (now - lastSpokeAt).TotalSeconds >= StillThereInterval.TotalSeconds)
            {
                lastStillThereAt = now;
                Say(new[] { "spotter/still_there" }, "still there", now);
            }
        }

        private void Announce(int leftCount, int rightCount, DateTime now)
        {
            if (overlapLeft && overlapRight)
            {
                Say(new[] { "spotter/in_the_middle" }, "three wide, you're in the middle", now);
            }
            else if (overlapLeft)
            {
                Say(new[] { leftCount > 1 ? "spotter/three_wide_on_right" : "spotter/car_left" },
                    leftCount > 1 ? "three wide, you're on the right" : "car left", now);
            }
            else if (overlapRight)
            {
                Say(new[] { rightCount > 1 ? "spotter/three_wide_on_left" : "spotter/car_right" },
                    rightCount > 1 ? "three wide, you're on the left" : "car right", now);
            }
            lastStillThereAt = now;
        }

        private void AnnounceClear(DateTime now)
        {
            if (overlapLeft || overlapRight)
            {
                // The other side is still occupied; the next AnnounceClear covers it.
                return;
            }

            Say(new[] { "spotter/clear_all_round" }, "clear all round", now);
        }

        private void Say(IReadOnlyList<string> clips, string description, DateTime now)
        {
            lastSpokeAt = now;
            say(clips, description);
        }
    }
}
