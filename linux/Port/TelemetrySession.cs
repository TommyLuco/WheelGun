using System;
using System.Threading;
using CrewChiefV4.PCars2;

namespace CrewChiefV4.Linux
{
    /// <summary>A telemetry source a frontend can start, stop and listen to.</summary>
    public interface ITelemetrySource : IDisposable
    {
        event Action<TelemetrySnapshot> Updated;

        event Action<string> Log;

        long FrameCount { get; }

        void Start(int port);

        void Stop();
    }

    /// <summary>One other car in the session, enough for gaps, the spotter and fastest-lap calls.</summary>
    public sealed class OpponentSnapshot
    {
        public int Id;
        public uint Position;
        public uint Laps;
        public double LapDistance;
        public double LastLapTimeSeconds;
        public double BestLapTimeSeconds;
        public bool InPits;
        public bool HasWorldPosition;
        public double WorldX;
        public double WorldZ;
    }

    /// <summary>
    /// One decoded telemetry frame, ready for a frontend to display.
    ///
    /// Both games fill the same fields. Values the game does not publish stay at their
    /// "unknown" default (0, or -1 for gaps), so the engineer can tell "no car ahead"
    /// from "the game has not told us", and the window shows a dash instead of a zero.
    /// </summary>
    public sealed class TelemetrySnapshot
    {
        public float SpeedKmh;
        public int Gear;
        public float Rpm;
        public float FuelLitres;
        public float FuelPercent;
        public uint Position;
        public uint Lap;
        public uint RaceState;
        public uint SessionState;
        public uint GameState;
        public int MaxLaps;
        public double LastLapTimeSeconds;
        public int Flag;
        public int Penalties;
        public string SessionLabel = "—";
        public long Frames;
        public DateTime ReceivedAt;

        /// <summary>Time to the car one place ahead in seconds; -1 when unknown.</summary>
        public double GapAheadSeconds = -1;

        /// <summary>Time to the car one place behind in seconds; -1 when unknown.</summary>
        public double GapBehindSeconds = -1;

        /// <summary>The game's own best lap for the player, 0 when it does not publish one.</summary>
        public double BestLapTimeSeconds;

        /// <summary>Seconds left in a timed session; 0 for a lap-limited or unknown session.</summary>
        public double SessionTimeRemaining;

        public bool InPits;
        public int PitStops;

        /// <summary>Tread temperatures in Celsius, front left, front right, rear left, rear right.</summary>
        public float[] TyreCelsius;

        /// <summary>Brake temperatures in Celsius, same order as the tyres.</summary>
        public float[] BrakeCelsius;

        public float AirCelsius;
        public float TrackCelsius;

        /// <summary>0 dry, 1 maximum rain.</summary>
        public float Raining;

        /// <summary>Distance around the current lap in metres; 0 when unknown.</summary>
        public double LapDistance;

        /// <summary>Lap length in metres; 0 when unknown.</summary>
        public double TrackLength;

        // ---- The rest is what the Windows mapper feeds its events and spotter ----

        /// <summary>Every other car in the session; empty when the game does not publish them.</summary>
        public OpponentSnapshot[] Opponents = Array.Empty<OpponentSnapshot>();

        /// <summary>Player world position and heading, needed by the overlap spotter.</summary>
        public bool HasWorldPosition;
        public double PlayerWorldX;
        public double PlayerWorldZ;
        public double PlayerRotationRadians;

        /// <summary>Player's last and best sector 1 and 2 times (domain: lap time).</summary>
        public double LastSector1Seconds;
        public double LastSector2Seconds;
        public double BestSector1Seconds;
        public double BestSector2Seconds;

        /// <summary>Full-course yellow state (-1 invalid, 0 none, 1 pending, 2 pits closed, 3 pit lead lap, 4 pits open, 5 last lap, 6 resume).</summary>
        public sbyte YellowFlagState;

        /// <summary>Per-sector yellow flags (0 none, 1 pending).</summary>
        public sbyte[] SectorFlags;

        /// <summary>rF2/LMU game phase: 5 green, 6 full course yellow, 8 session over, 0 in the garage.</summary>
        public byte GamePhase;

        public bool SafetyCarActive;

        /// <summary>Tread remaining used as percent worn, 0 new to 100 worn, same wheel order as the tyres.</summary>
        public float[] TyreWearPercent;

        public float[] TyrePressureKpa;

        /// <summary>LMU hybrid virtual energy; 0 when the car has none.</summary>
        public float VirtualEnergy;

        /// <summary>True once the session has finished for the player.</summary>
        public bool Finished;
    }

    /// <summary>
    /// Runs upstream's PCars2 UDP reader on a background thread and publishes decoded
    /// frames. The GUI and any future frontend share this instead of touching the
    /// reader directly.
    /// </summary>
    public sealed class TelemetrySession : ITelemetrySource
    {
        private Thread worker;
        private volatile bool running;
        private PCars2UDPreader reader;
        private int port = 5606;

        public event Action<TelemetrySnapshot> Updated;

        public event Action<string> Log;

        public bool IsRunning => running;

        public int Port => port;

        public long FrameCount => frameCount;

        private long frameCount;
        private int readErrors;

        public void Start(int udpPort)
        {
            if (running)
            {
                return;
            }
            port = udpPort;
            UserSettings.GetUserSettings().Set("udp_data_port", port);
            reader = new PCars2UDPreader();
            running = true;
            worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "crewchief-telemetry",
            };
            worker.Start();
            Log?.Invoke($"Listening for Project CARS 2 / AMS2 telemetry on udp {port}");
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
                reader?.stop();
            }
            catch (Exception error)
            {
                Log?.Invoke($"error stopping reader: {error.Message}");
            }
            worker?.Join(2000);
            worker = null;
            reader = null;
            Log?.Invoke("Telemetry stopped");
        }

        public void Dispose() => Stop();

        private void Loop()
        {
            long frames = 0;
            while (running)
            {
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
                            Console.Error.WriteLine($"session read error: {error.GetType().Name}: {error.Message}");
                        }
                        Log?.Invoke($"read error: {error.Message}");
                        Thread.Sleep(250);
                    }
                    continue;
                }

                if (raw is PCars2SharedMemoryReader.PCars2StructWrapper wrapper)
                {
                    frames++;
                    frameCount = frames;
                    try
                    {
                        Updated?.Invoke(Build(wrapper, frames));
                    }
                    catch (Exception error)
                    {
                        Console.Error.WriteLine($"session display error: {error}");
                        Log?.Invoke($"display error: {error.Message}");
                    }
                }
                Thread.Sleep(33);
            }
        }

        private static string SessionName(uint sessionState) => sessionState switch
        {
            1 => "practice",
            2 => "test",
            3 => "qualify",
            4 => "formation",
            5 => "race",
            6 => "time attack",
            _ => "—",
        };

        /// <summary>Decodes one PCars2 frame; shared with the headless CLI's periodic print.</summary>
        public static TelemetrySnapshot Build(PCars2SharedMemoryReader.PCars2StructWrapper wrapper, long frames)
        {
            var data = wrapper.data;
            var snapshot = new TelemetrySnapshot
            {
                SpeedKmh = data.mSpeed * 3.6f,
                Gear = data.mGear,
                Rpm = data.mRpm,
                FuelLitres = data.mFuelCapacity * data.mFuelLevel,
                FuelPercent = data.mFuelLevel * 100f,
                RaceState = data.mRaceState,
                SessionState = data.mSessionState,
                GameState = data.mGameState,
                SessionLabel = SessionName(data.mSessionState),
                // The UDP race-definition packet carries the split times to the cars
                // immediately ahead and behind, which is how the Windows spotter gets
                // its gaps; -1 means the game has not filled it in yet.
                GapAheadSeconds = data.mSplitTimeAhead > 0 ? data.mSplitTimeAhead : -1,
                GapBehindSeconds = data.mSplitTimeBehind > 0 ? data.mSplitTimeBehind : -1,
                BestLapTimeSeconds = data.mPersonalFastestLapTime > 0 ? data.mPersonalFastestLapTime : 0,
                // mEventTimeRemaining is milliseconds, -1 when the session is lap limited;
                // a few milliseconds of noise is not a session clock either.
                SessionTimeRemaining = data.mEventTimeRemaining > 1000 ? data.mEventTimeRemaining / 1000.0 : 0,
                InPits = data.mPitMode is >= 1 and <= 4,
                TrackLength = data.mTrackLength,
                Frames = frames,
                ReceivedAt = DateTime.Now,
            };

            var participants = data.mParticipantData;
            var viewed = data.mViewedParticipantIndex;
            if (participants != null && viewed >= 0 && viewed < participants.Length)
            {
                snapshot.Position = participants[viewed].mRacePosition;
                snapshot.Lap = participants[viewed].mCurrentLap;
                snapshot.LapDistance = participants[viewed].mCurrentLapDistance;
            }

            // Tyre tread and brake temperatures are the same fields the Windows mapper
            // uses; the tread values arrive in Kelvin, the brakes already in Celsius.
            // The arrays always exist once the packet has been merged, but until the game
            // fills them they are zeros: 0 K is -273 C, so only believable readings are
            // published and the window shows a dash otherwise.
            if (data.mTyreTreadTemp != null && data.mTyreTreadTemp.Length >= 4
                && data.mTyreTreadTemp[0] > 100 && data.mTyreTreadTemp[1] > 100
                && data.mTyreTreadTemp[2] > 100 && data.mTyreTreadTemp[3] > 100)
            {
                snapshot.TyreCelsius = new[]
                {
                    data.mTyreTreadTemp[0] - 273.15f,
                    data.mTyreTreadTemp[1] - 273.15f,
                    data.mTyreTreadTemp[2] - 273.15f,
                    data.mTyreTreadTemp[3] - 273.15f,
                };
            }
            if (data.mBrakeTempCelsius != null && data.mBrakeTempCelsius.Length >= 4
                && data.mBrakeTempCelsius[0] > 0 && data.mBrakeTempCelsius[1] > 0
                && data.mBrakeTempCelsius[2] > 0 && data.mBrakeTempCelsius[3] > 0)
            {
                snapshot.BrakeCelsius = new[]
                {
                    data.mBrakeTempCelsius[0],
                    data.mBrakeTempCelsius[1],
                    data.mBrakeTempCelsius[2],
                    data.mBrakeTempCelsius[3],
                };
            }
            if (data.mTyreWear != null && data.mTyreWear.Length >= 4)
            {
                snapshot.TyreWearPercent = new[]
                {
                    data.mTyreWear[0] * 100f,
                    data.mTyreWear[1] * 100f,
                    data.mTyreWear[2] * 100f,
                    data.mTyreWear[3] * 100f,
                };
            }
            return snapshot;
        }
    }
}
