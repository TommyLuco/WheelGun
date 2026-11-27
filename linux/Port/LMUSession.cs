using System;
using System.Collections.Generic;
using System.Threading;
using CrewChiefV4.rFactor2;
using rF2SharedMemory.LMUData;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Le Mans Ultimate / rFactor 2 telemetry.
    ///
    /// LMU publishes telemetry only through rFactor2SharedMemoryMapPlugin into Windows
    /// named memory. Proton keeps that inside the prefix, so this reads the buffers the
    /// Wine plugin build (or a bridge such as winecarte / simshmbridge) exports to
    /// /dev/shm under the rF2 SMMP names. Upstream's reader, structs and versioned
    /// double-buffer logic do the actual work.
    /// </summary>
    public sealed class LMUSession : ITelemetrySource
    {
        private Thread worker;
        private volatile bool running;
        private LMUSharedMemoryReader reader;
        private long frameCount;
        private int readErrors;
        private int displayErrors;
        private bool warnedMissing;
        private bool setupSignalled;

        public event Action<TelemetrySnapshot> Updated;

        public event Action<string> Log;

        /// <summary>Raised once when LMU has no exported buffers, so the UI can offer setup.</summary>
        public event Action SetupRequired;

        public long FrameCount => frameCount;

        public void Start(int port)
        {
            if (running)
            {
                return;
            }

            // Upstream's reader logs CrewChief.gameDefinition.friendlyName.
            CrewChiefV4.CrewChief.gameDefinition = new CrewChiefV4.GameDefinition
            {
                friendlyName = "Le Mans Ultimate",
            };

            var missing = Array.FindAll(
                new[]
                {
                    rF2SharedMemory.LMUConstants.MM_TELEMETRY_FILE_NAME,
                    rF2SharedMemory.LMUConstants.MM_SCORING_FILE_NAME,
                    rF2SharedMemory.LMUConstants.MM_RULES_FILE_NAME,
                    rF2SharedMemory.LMUConstants.MM_EXTENDED_FILE_NAME,
                },
                name => !rF2SharedMemory.SharedMemoryFiles.Exists(name));
            if (missing.Length > 0)
            {
                Log?.Invoke($"waiting for LMU shared memory: not exported in {rF2SharedMemory.SharedMemoryFiles.Directory}: {string.Join(", ", missing)}");
                Log?.Invoke("on Proton the game needs the Wine shared memory plugin: run ./crewchief-linux --lmu-doctor, then --install-lmu-plugin");
            }

            reader = new LMUSharedMemoryReader();
            running = true;
            worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "crewchief-lmu",
            };
            worker.Start();

        }

        public void Stop()
        {
            if (!running)
            {
                return;
            }
            running = false;
            try
            {
                reader?.Dispose();
            }
            catch (Exception error)
            {
                Log?.Invoke($"error closing shared memory: {error.Message}");
            }
            worker?.Join(2000);
            worker = null;
            reader = null;
            Log?.Invoke("Le Mans Ultimate telemetry stopped");
        }

        public void Dispose() => Stop();

        private void Loop()
        {
            while (running)
            {
                // Do not hammer the reader while the Proton plugin has not exported anything;
                // this also keeps the console to one explanation instead of one per second.
                if (!rF2SharedMemory.SharedMemoryFiles.Exists(rF2SharedMemory.LMUConstants.MM_TELEMETRY_FILE_NAME))
                {
                    if (!warnedMissing)
                    {
                        warnedMissing = true;
                        Log?.Invoke("LMU buffers are not exported yet; run ./crewchief-linux --lmu-doctor for the Proton setup check");
                        if (!setupSignalled)
                        {
                            setupSignalled = true;
                            SetupRequired?.Invoke();
                        }
                    }
                    Thread.Sleep(2000);
                    continue;
                }
                warnedMissing = false;

                object raw = null;
                try
                {
                    raw = reader.ReadGameData(false);
                }
                catch (Exception error)
                {
                    if (running)
                    {
                        if (readErrors < 3)
                        {
                            readErrors++;
                            Log?.Invoke($"LMU shared memory unavailable: {error.Message}");
                        }
                        Thread.Sleep(1000);
                    }
                    continue;
                }

                if (raw is RF2_LMUSharedMemoryReader.RF2_LMUStructWrapper wrapper)
                {
                    frameCount++;
                    try
                    {
                        Updated?.Invoke(Decode(wrapper, frameCount));
                    }
                    catch (Exception error)
                    {
                        // Surfaced in the window too: a launcher-started GUI has no console,
                        // so a decode failure used to look like the engineer ignoring the game.
                        if (displayErrors < 3)
                        {
                            displayErrors++;
                            Log?.Invoke($"LMU display error: {error.Message}");
                        }
                        Console.Error.WriteLine($"LMU display error: {error}");
                    }
                }
                Thread.Sleep(33);
            }
        }

        public static TelemetrySnapshot Decode(RF2_LMUSharedMemoryReader.RF2_LMUStructWrapper wrapper, long frames)
        {
            var info = wrapper.scoring.mScoringInfo;
            var snapshot = new TelemetrySnapshot
            {
                Frames = frames,
                ReceivedAt = DateTime.Now,
                SessionLabel = SessionName(info.mSession),
                // LMU reports int.MaxValue for a timed session; treat that as "no lap
                // limit" or every laps-remaining call gets a 2-billion-lap race.
                MaxLaps = info.mMaxLaps is > 0 and < 10000 ? info.mMaxLaps : 0,
                SessionTimeRemaining = SessionRemaining(info),
                TrackLength = info.mLapDist,
                AirCelsius = (float)info.mAmbientTemp,
                TrackCelsius = (float)info.mTrackTemp,
                Raining = (float)info.mRaining,
                // Full-course yellow, local sector yellows, the safety car and the
                // session phase all live in the scoring/rules buffers the reader already
                // opens; the Windows flags monitor is built on these.
                YellowFlagState = info.mYellowFlagState,
                GamePhase = info.mGamePhase,
                SafetyCarActive = wrapper.rules.mTrackRules.mSafetyCarActive != 0,
                // Phase 7 is stopped, 8 is over, 9 is the paused/heartbeat value.
                Finished = info.mGamePhase == 8,
            };
            if (info.mSectorFlag != null)
            {
                snapshot.SectorFlags = (sbyte[])info.mSectorFlag.Clone();
            }

            var telemetry = wrapper.telemetry;
            var scoring = wrapper.scoring;
            if (telemetry.mVehicles == null || telemetry.mNumVehicles <= 0 || scoring.mVehicles == null)
            {
                return snapshot;
            }

            // Find the player's car: scoring marks it, telemetry carries the physics.
            // Online LMU sessions do not always set mIsPlayer, so the local control flag
            // (mControl == 0) is the fallback; without it the engineer stayed silent
            // because it was reading another car's physics with no position or laps.
            var playerId = -1;
            var playerIndex = -1;
            var scoringCount = Math.Min(scoring.mScoringInfo.mNumVehicles, scoring.mVehicles.Length);
            for (var i = 0; i < scoringCount; i++)
            {
                if (scoring.mVehicles[i].mIsPlayer == 1)
                {
                    playerIndex = i;
                    break;
                }
            }
            if (playerIndex < 0)
            {
                for (var i = 0; i < scoringCount; i++)
                {
                    if (scoring.mVehicles[i].mControl == 0)
                    {
                        playerIndex = i;
                        break;
                    }
                }
            }

            if (playerIndex >= 0)
            {
                var playerScoring = scoring.mVehicles[playerIndex];
                playerId = playerScoring.mID;
                snapshot.Position = playerScoring.mPlace;
                snapshot.Lap = (uint)Math.Max(0, (int)playerScoring.mTotalLaps);
                snapshot.LastLapTimeSeconds = playerScoring.mLastLapTime;
                snapshot.BestLapTimeSeconds = playerScoring.mBestLapTime > 0 ? playerScoring.mBestLapTime : 0;
                snapshot.Flag = playerScoring.mFlag;
                snapshot.Penalties = Math.Max(0, (int)playerScoring.mNumPenalties);
                snapshot.InPits = playerScoring.mInPits != 0;
                snapshot.PitStops = Math.Max(0, (int)playerScoring.mNumPitstops);
                snapshot.LapDistance = playerScoring.mLapDist;
                // Time behind the car in the next higher place; LMU leaves it at 0 for
                // the leader and while it has not computed a gap yet.
                snapshot.GapAheadSeconds = playerScoring.mTimeBehindNext > 0 ? playerScoring.mTimeBehindNext : -1;

                // Sector 2's values are cumulative from the start of the lap (upstream
                // subtracts sector 1), so turn both into sector durations.
                snapshot.LastSector1Seconds = playerScoring.mLastSector1;
                snapshot.LastSector2Seconds = playerScoring.mLastSector2 > playerScoring.mLastSector1
                    ? playerScoring.mLastSector2 - playerScoring.mLastSector1
                    : 0;
                snapshot.BestSector1Seconds = playerScoring.mBestSector1;
                snapshot.BestSector2Seconds = playerScoring.mBestSector2 > playerScoring.mBestSector1
                    ? playerScoring.mBestSector2 - playerScoring.mBestSector1
                    : 0;
            }

            var telemetryCount = Math.Min(telemetry.mNumVehicles, telemetry.mVehicles.Length);
            var index = -1;
            if (playerId < 0 && telemetryCount > 0)
            {
                // No scoring match at all (menus, replays): best effort on the first car.
                index = 0;
            }
            for (var i = 0; i < telemetryCount && playerId >= 0; i++)
            {
                if (telemetry.mVehicles[i].mID == playerId)
                {
                    index = i;
                    break;
                }
            }
            if (index < 0 && playerIndex >= 0 && playerIndex < telemetryCount)
            {
                // Slots usually line up even when the IDs do not (online session joins).
                index = playerIndex;
            }

            if (index >= 0)
            {
                var player = telemetry.mVehicles[index];
                var velocity = player.mLocalVel;
                snapshot.SpeedKmh = (float)(Math.Sqrt(
                    velocity.x * velocity.x + velocity.y * velocity.y + velocity.z * velocity.z) * 3.6);
                snapshot.Gear = player.mGear;
                snapshot.Rpm = (float)player.mEngineRPM;
                snapshot.FuelLitres = (float)player.mFuel;
                snapshot.FuelPercent = player.mFuelCapacity > 0
                    ? (float)(player.mFuel / player.mFuelCapacity * 100.0)
                    : 0f;

                // LMU publishes the gaps to the cars in the places directly ahead and
                // behind; they are the values its own HUD shows, so prefer them to a
                // distance/speed estimate.
                if (player.mTimeGapPlaceAhead > 0 && player.mTimeGapPlaceAhead < 600)
                {
                    snapshot.GapAheadSeconds = player.mTimeGapPlaceAhead;
                }
                if (player.mTimeGapPlaceBehind > 0 && player.mTimeGapPlaceBehind < 600)
                {
                    snapshot.GapBehindSeconds = player.mTimeGapPlaceBehind;
                }

                if (player.mWheels != null && player.mWheels.Length >= 4)
                {
                    var tyres = new float[4];
                    var brakes = new float[4];
                    var haveTyres = false;
                    var haveBrakes = false;
                    for (var wheel = 0; wheel < 4; wheel++)
                    {
                        var data = player.mWheels[wheel];
                        // Zeroed buffers read as 0 K; only believable readings are published.
                        if (data.mTemperature != null && data.mTemperature.Length >= 3)
                        {
                            var averageKelvin = (data.mTemperature[0] + data.mTemperature[1] + data.mTemperature[2]) / 3.0;
                            if (averageKelvin > 200)
                            {
                                tyres[wheel] = (float)(averageKelvin - 273.15);
                                haveTyres = true;
                            }
                        }
                        if (data.mBrakeTemp > 0)
                        {
                            brakes[wheel] = (float)data.mBrakeTemp;
                            haveBrakes = true;
                        }
                    }
                    if (haveTyres)
                    {
                        snapshot.TyreCelsius = tyres;
                    }
                    if (haveBrakes)
                    {
                        snapshot.BrakeCelsius = brakes;
                    }
                }

                // mWear is the fraction of tread remaining; the engineer talks in
                // percent worn, like upstream's mapper.
                if (player.mWheels != null && player.mWheels.Length >= 4)
                {
                    var wear = new float[4];
                    var pressures = new float[4];
                    var haveWear = false;
                    var havePressure = false;
                    for (var wheel = 0; wheel < 4; wheel++)
                    {
                        var data = player.mWheels[wheel];
                        if (data.mWear > 0.001 && data.mWear <= 1.0)
                        {
                            wear[wheel] = (float)((1.0 - data.mWear) * 100.0);
                            haveWear = true;
                        }
                        if (data.mPressure > 0)
                        {
                            pressures[wheel] = (float)data.mPressure;
                            havePressure = true;
                        }
                    }
                    if (haveWear)
                    {
                        snapshot.TyreWearPercent = wear;
                    }
                    if (havePressure)
                    {
                        snapshot.TyrePressureKpa = pressures;
                    }
                }

                snapshot.VirtualEnergy = player.mVirtualEnergy;
                snapshot.PlayerWorldX = player.mPos.x;
                snapshot.PlayerWorldZ = player.mPos.z;
                snapshot.HasWorldPosition = player.mPos.x != 0 || player.mPos.z != 0;
                if (player.mOri != null && player.mOri.Length > rF2SharedMemory.LMUConstants.RowZ)
                {
                    var row = player.mOri[rF2SharedMemory.LMUConstants.RowZ];
                    snapshot.PlayerRotationRadians = Math.Atan2(row.x, row.z);
                }
            }

            // The rest of the field: places and lap distances for traffic calls, and world
            // positions for the overlap spotter (telemetry carries them when the plugin
            // exports the full field; scoring carries them too, so either will do).
            var telemetryPositions = new Dictionary<int, int>();
            var telemetryVehicles = Math.Min(telemetry.mNumVehicles, telemetry.mVehicles.Length);
            for (var i = 0; i < telemetryVehicles; i++)
            {
                telemetryPositions[telemetry.mVehicles[i].mID] = i;
            }
            var opponents = new List<OpponentSnapshot>();
            for (var i = 0; i < scoringCount; i++)
            {
                if (i == playerIndex)
                {
                    continue;
                }
                var vehicle = scoring.mVehicles[i];
                var opponent = new OpponentSnapshot
                {
                    Id = vehicle.mID,
                    Position = vehicle.mPlace,
                    Laps = (uint)Math.Max(0, (int)vehicle.mTotalLaps),
                    LapDistance = vehicle.mLapDist,
                    LastLapTimeSeconds = vehicle.mLastLapTime,
                    BestLapTimeSeconds = vehicle.mBestLapTime,
                    InPits = vehicle.mInPits != 0,
                };
                if (telemetryPositions.TryGetValue(vehicle.mID, out var telemetryIndex))
                {
                    var other = telemetry.mVehicles[telemetryIndex];
                    opponent.WorldX = other.mPos.x;
                    opponent.WorldZ = other.mPos.z;
                    opponent.HasWorldPosition = true;
                }
                else if (vehicle.mPos.x != 0 || vehicle.mPos.z != 0)
                {
                    opponent.WorldX = vehicle.mPos.x;
                    opponent.WorldZ = vehicle.mPos.z;
                    opponent.HasWorldPosition = true;
                }
                opponents.Add(opponent);
            }
            snapshot.Opponents = opponents.ToArray();

            // The telemetry buffer can lag the scoring one (or omit the player's entry
            // entirely); scoring also carries velocity, so use it rather than reporting a
            // parked car while the race is running.
            if (snapshot.SpeedKmh < 0.5f && playerIndex >= 0)
            {
                var velocity = scoring.mVehicles[playerIndex].mLocalVel;
                snapshot.SpeedKmh = (float)(Math.Sqrt(
                    velocity.x * velocity.x + velocity.y * velocity.y + velocity.z * velocity.z) * 3.6);
            }
            return snapshot;
        }

        /// <summary>
        /// Seconds left in a timed session. LMU publishes a dedicated remaining value and a
        /// session end time; a lap-limited session has neither, and returns 0.
        /// </summary>
        private static double SessionRemaining(rF2ScoringInfo info)
        {
            if (info.mSessionTimeRemaining > 0)
            {
                return info.mSessionTimeRemaining;
            }
            // mEndET is unset (very large) for lap-limited sessions.
            if (info.mEndET > 0 && info.mEndET < 7 * 24 * 3600 && info.mCurrentET > 0 && info.mEndET > info.mCurrentET)
            {
                return info.mEndET - info.mCurrentET;
            }
            return 0;
        }

        private static string SessionName(int session) => session switch
        {
            0 => "test day",
            >= 1 and <= 4 => "practice",
            >= 5 and <= 8 => "qualify",
            9 => "warmup",
            >= 10 and <= 13 => "race",
            _ => "—",
        };
    }
}
