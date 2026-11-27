using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using CrewChiefV4;
using CrewChiefV4.PCars2;
using CrewChiefV4.rFactor2;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Linux entry point. It drives upstream's own PCars2 UDP reader and prints the
    /// decoded state, which is the first working slice of the port: everything below
    /// this file (packet parsing, struct layout, packet ordering, data assembly) is the
    /// original CrewChiefV4 code.
    /// </summary>
    public static class LinuxProgram
    {
        private static long lastPrintTicks;

        public static int Main(string[] args)
        {
            var port = 5606;
            var duration = -1.0;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port":
                        port = int.Parse(args[++i]);
                        break;
                    case "--duration":
                        duration = double.Parse(args[++i]);
                        break;
                    case "--sizes":
                        PrintStructSizes();
                        return 0;
                    case "--lmu-selftest":
                        return LMUSelfTest.Run(Array.IndexOf(args, "--keep") < 0);
                    case "--lmu-dump":
                        return LmuDump();
                    case "--languages":
                        return PrintLanguages();
                    case "--packs":
                        return PrintPacks();
                    case "--audio-test":
                        return AudioTest();
                    case "--lmu-doctor":
                        return LmuDoctor();
                    case "--install-lmu-plugin":
                        return InstallLmuPlugin(Array.IndexOf(args, "--wait") >= 0);
                    case "--lmu-setup":
                        return SetupLmu();
                    case "--engineer-test":
                        return EngineerTest();
                    case "--download-pack":
                        return DownloadPack(ParsePackKind(args[++i]));
                    case "--install-pack":
                    {
                        var kind = ParsePackKind(args[++i]);
                        var zip = args[++i];
                        var version = i + 1 < args.Length && double.TryParse(args[i + 1], out var parsed) ? double.Parse(args[++i]) : 0;
                        return InstallPack(kind, zip, version);
                    }
                    case "--install-language":
                        return InstallLanguage(args[++i]);
                    case "--help":
                    case "-h":
                        PrintHelp();
                        return 0;
                    default:
                        Console.Error.WriteLine($"unknown argument: {args[i]}");
                        PrintHelp();
                        return 2;
                }
            }

            UserSettings.GetUserSettings().Set("udp_data_port", port);

            Console.WriteLine($"CrewChiefV4 Linux port - waiting for Project CARS 2 / AMS2 telemetry on udp {port}");
            Console.WriteLine($"settings file: {UserSettings.GetUserSettings().SettingsFile}");

            var reader = new PCars2UDPreader();
            var started = Environment.TickCount64;
            var frames = 0;

            try
            {
                while (duration < 0 || (Environment.TickCount64 - started) / 1000.0 < duration)
                {
                    var wrapper = reader.ReadGameData(false) as PCars2SharedMemoryReader.PCars2StructWrapper;
                    if (wrapper != null)
                    {
                        frames++;
                        if (wrapper.ticksWhenRead - lastPrintTicks > TimeSpan.TicksPerSecond)
                        {
                            lastPrintTicks = wrapper.ticksWhenRead;
                            PrintState(wrapper);
                        }
                    }
                    Thread.Sleep(50);
                }
            }
            finally
            {
                reader.Dispose();
            }

            Console.WriteLine($"Stopped after {frames} decoded frames.");
            return 0;
        }

        private static void PrintState(PCars2SharedMemoryReader.PCars2StructWrapper wrapper)
        {
            var data = wrapper.data;
            var snapshot = TelemetrySession.Build(wrapper, 0);
            Console.WriteLine(
                $"P{snapshot.Position} lap {snapshot.Lap} | {snapshot.SpeedKmh,6:F1} km/h gear {snapshot.Gear,2} {snapshot.Rpm,5:F0} rpm | " +
                $"fuel {snapshot.FuelLitres,5:F1} L ({snapshot.FuelPercent,3:F0}%) | " +
                $"gap {TelemetryFormat.Gap(snapshot.GapAheadSeconds)} / {TelemetryFormat.Gap(snapshot.GapBehindSeconds)} | " +
                $"best {TelemetryFormat.Lap(snapshot.BestLapTimeSeconds)} | tyres {TelemetryFormat.Tyres(snapshot.TyreCelsius)} | " +
                $"left {TelemetryFormat.SessionTime(snapshot.SessionTimeRemaining)} | " +
                $"game {data.mGameState} session {data.mSessionState} race {data.mRaceState}");
        }

        private static void PrintStructSizes()
        {
            Console.WriteLine($"telemetry           = {Marshal.SizeOf(typeof(sTelemetryData))} (upstream constant {UDPPacketSizes.telemetryPacketSize})");
            Console.WriteLine($"raceDefinition      = {Marshal.SizeOf(typeof(sRaceData))} (upstream constant {UDPPacketSizes.raceDataPacketSize})");
            Console.WriteLine($"participants        = {Marshal.SizeOf(typeof(sParticipantsData))} (upstream constant {UDPPacketSizes.participantsDataPacketSize})");
            Console.WriteLine($"timings             = {Marshal.SizeOf(typeof(sTimingsData))} (upstream constant {UDPPacketSizes.timingsDataPacketSize})");
            Console.WriteLine($"gameState           = {Marshal.SizeOf(typeof(sGameStateData))} (upstream constant {UDPPacketSizes.gameStateDataPacketSize})");
            Console.WriteLine($"timeStats           = {Marshal.SizeOf(typeof(sTimeStatsData))} (upstream constant {UDPPacketSizes.timeStatsPacketSize})");

            var buffer = new byte[Marshal.SizeOf(typeof(sTimingsData))];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var timings = (sTimingsData)Marshal.PtrToStructure(handle.AddrOfPinnedObject(), typeof(sTimingsData));
                Console.WriteLine($"marshal sTimingsData.sParticipants == null: {timings.sParticipants == null}");
                if (timings.sParticipants != null && timings.sParticipants.Length > 0)
                {
                    Console.WriteLine($"marshal sParticipants[0].sWorldPosition == null: {timings.sParticipants[0].sWorldPosition == null}");
                }
            }
            finally
            {
                handle.Free();
            }
        }

        private static int PrintLanguages()
        {
            Console.WriteLine($"active voice language: {LanguagePacks.ActiveLanguage}");
            Console.WriteLine($"user sounds:    {LanguagePacks.UserSoundsDirectory}");
            Console.WriteLine($"bundled sounds: {LanguagePacks.BundledSoundsDirectory}");

            List<LanguagePack> packs;
            try
            {
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                packs = LanguagePacks.AvailableAsync(timeout.Token).GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                Console.WriteLine($"voice pack catalogue unavailable: {error.Message}");
                packs = LanguagePacks.Installed();
            }

            foreach (var pack in packs)
            {
                Console.WriteLine($"  {pack.Describe()}");
                if (pack.DownloadUrl != null)
                {
                    Console.WriteLine($"      download: {pack.DownloadUrl}");
                }
            }
            return 0;
        }

        private static PackKind ParsePackKind(string value) => value.ToLowerInvariant() switch
        {
            "sound" or "soundpack" or "sound-pack" => PackKind.SoundPack,
            "drivers" or "drivernames" or "driver-names" => PackKind.DriverNames,
            "personalisations" or "personalisations" => PackKind.Personalisations,
            _ => throw new ArgumentException($"unknown pack '{value}' (sound, drivers, personalisations)"),
        };

        /// <summary>
        /// Reads the LMU buffers once and prints what the race engineer sees. Used to tell a
        /// silent session apart from a broken decode: the raw player car, the decoded
        /// snapshot, and the clip the engineer would speak for that frame.
        /// </summary>
        private static int LmuDump()
        {
            var reader = new LMUSharedMemoryReader();
            try
            {
                if (reader.ReadGameData(false) is not RF2_LMUSharedMemoryReader.RF2_LMUStructWrapper data)
                {
                    Console.WriteLine("LMU reader returned no data");
                    return 1;
                }

                var info = data.scoring.mScoringInfo;
                Console.WriteLine($"buffers: {rF2SharedMemory.SharedMemoryFiles.Directory}");
                Console.WriteLine($"scoring: session {info.mSession} ({LMUSession.Decode(data, 1).SessionLabel}), " +
                                  $"maxLaps {info.mMaxLaps}, vehicles {info.mNumVehicles}, gamePhase {info.mGamePhase}, " +
                                  $"sessionStarted {data.extended.mSessionStarted}");
                Console.WriteLine($"telemetry: vehicles {data.telemetry.mNumVehicles}");

                var scoringCount = Math.Min(info.mNumVehicles, data.scoring.mVehicles.Length);
                for (var i = 0; i < scoringCount; i++)
                {
                    var vehicle = data.scoring.mVehicles[i];
                    Console.WriteLine($"  scoring[{i}] id {vehicle.mID} player {vehicle.mIsPlayer} place {vehicle.mPlace} " +
                                      $"laps {vehicle.mTotalLaps} inPits {vehicle.mInPits}");
                }

                var snapshot = LMUSession.Decode(data, 2);
                Console.WriteLine($"decoded: {snapshot.SessionLabel} P{snapshot.Position} lap {snapshot.Lap}/{snapshot.MaxLaps} " +
                                  $"{snapshot.SpeedKmh:0.0} km/h gear {snapshot.Gear} {snapshot.Rpm:0} rpm " +
                                  $"fuel {snapshot.FuelLitres:0.0} l ({snapshot.FuelPercent:0}%), " +
                                  $"flag {snapshot.Flag}, penalties {snapshot.Penalties}");
                Console.WriteLine($"  gaps: {TelemetryFormat.Gap(snapshot.GapAheadSeconds)} ahead, " +
                                  $"{TelemetryFormat.Gap(snapshot.GapBehindSeconds)} behind; " +
                                  $"best lap {TelemetryFormat.Lap(snapshot.BestLapTimeSeconds)}; " +
                                  $"tyres {TelemetryFormat.Tyres(snapshot.TyreCelsius)}; " +
                                  $"session {TelemetryFormat.SessionTime(snapshot.SessionTimeRemaining)} left; " +
                                  $"pits {(snapshot.InPits ? "yes" : "no")} ({snapshot.PitStops} stops)");
                Console.WriteLine($"  track {snapshot.TrackLength:0} m, air {snapshot.AirCelsius:0.0} C, " +
                                  $"track {snapshot.TrackCelsius:0.0} C, rain {snapshot.Raining:0.00}");
                Console.WriteLine($"  flags: yellow state {snapshot.YellowFlagState}, sector flags " +
                                  $"{string.Join("/", snapshot.SectorFlags ?? Array.Empty<sbyte>())}, " +
                                  $"game phase {snapshot.GamePhase}, safety car {(snapshot.SafetyCarActive ? "ACTIVE" : "no")}, " +
                                  $"finished {(snapshot.Finished ? "yes" : "no")}");
                Console.WriteLine($"  sectors: last {(snapshot.LastSector1Seconds > 0 ? snapshot.LastSector1Seconds.ToString("0.000") : "—")}" +
                                  $" / {(snapshot.LastSector2Seconds > 0 ? snapshot.LastSector2Seconds.ToString("0.000") : "—")}, " +
                                  $"best {(snapshot.BestSector1Seconds > 0 ? snapshot.BestSector1Seconds.ToString("0.000") : "—")}" +
                                  $" / {(snapshot.BestSector2Seconds > 0 ? snapshot.BestSector2Seconds.ToString("0.000") : "—")}");
                Console.WriteLine($"  tyres: wear {(snapshot.TyreWearPercent == null ? "—" : string.Join("/", Array.ConvertAll(snapshot.TyreWearPercent, value => value.ToString("0"))) + "%")}, " +
                                  $"pressure {(snapshot.TyrePressureKpa == null ? "—" : string.Join("/", Array.ConvertAll(snapshot.TyrePressureKpa, value => value.ToString("0"))) + " kPa")}, " +
                                  $"virtual energy {snapshot.VirtualEnergy:0.00}");
                Console.WriteLine($"  world position: {(snapshot.HasWorldPosition ? $"{snapshot.PlayerWorldX:0.0},{snapshot.PlayerWorldZ:0.0} heading {snapshot.PlayerRotationRadians * 180 / Math.PI:0.0} deg" : "—")}");

                var telemetryCount = Math.Min(data.telemetry.mNumVehicles, data.telemetry.mVehicles.Length);
                for (var i = 0; i < telemetryCount; i++)
                {
                    var vehicle = data.telemetry.mVehicles[i];
                    var speed = Math.Sqrt(vehicle.mLocalVel.x * vehicle.mLocalVel.x
                        + vehicle.mLocalVel.y * vehicle.mLocalVel.y
                        + vehicle.mLocalVel.z * vehicle.mLocalVel.z) * 3.6;
                    Console.WriteLine($"  telemetry[{i}] id {vehicle.mID} {speed:0.0} km/h gear {vehicle.mGear} " +
                                      $"{vehicle.mEngineRPM:0} rpm fuel {vehicle.mFuel:0.0} l");
                }

                Console.WriteLine($"opponents: {snapshot.Opponents.Length} in scoring, " +
                                  $"{snapshot.Opponents.Count(o => o.HasWorldPosition)} with world positions");
                var probe = Spotter.Probe(snapshot);
                var spotterWhy = snapshot.InPits ? " (in the pits: spotter silent)"
                    : snapshot.SpeedKmh < 18 ? " (below 18 km/h: spotter silent)" : string.Empty;
                Console.WriteLine($"  spotter: {probe.Left} left, {probe.Right} right, {probe.Nearby} within 20 m{spotterWhy}");
                foreach (var opponent in snapshot.Opponents
                    .OrderBy(o => o.Position == 0 ? int.MaxValue : o.Position)
                    .Take(6))
                {
                    var distance = opponent.HasWorldPosition && snapshot.HasWorldPosition
                        ? $"{Math.Sqrt(Math.Pow(opponent.WorldX - snapshot.PlayerWorldX, 2) + Math.Pow(opponent.WorldZ - snapshot.PlayerWorldZ, 2)):0.0} m"
                        : "—";
                    var side = opponent.HasWorldPosition && snapshot.HasWorldPosition
                        ? Spotter.SideOf(snapshot, opponent, false, false) switch { > 0 => "left", < 0 => "right", _ => "—" }
                        : "—";
                    Console.WriteLine($"  P{opponent.Position} id {opponent.Id} laps {opponent.Laps} " +
                                      $"dist {opponent.LapDistance:0.0} last {TelemetryFormat.Lap(opponent.LastLapTimeSeconds)} " +
                                      $"best {TelemetryFormat.Lap(opponent.BestLapTimeSeconds)} " +
                                      $"pits {(opponent.InPits ? "yes" : "no")} position " +
                                      $"{(opponent.HasWorldPosition ? $"{opponent.WorldX:0.0},{opponent.WorldZ:0.0}" : "—")} " +
                                      $"distance {distance} side {side}");
                }

                Console.WriteLine("engineer would say:");
                var spoke = false;
                var engineer = new RaceEngineer((clips, description, urgent) =>
                {
                    Console.WriteLine($"  {string.Join(" + ", clips)}  ({description})" +
                                      (urgent ? "  [urgent]" : string.Empty));
                    spoke = true;
                    return true;
                });
                engineer.OnSnapshot(snapshot);
                if (!spoke)
                {
                    Console.WriteLine("  (nothing on this frame)");
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"LMU dump failed: {error.Message}");
                return 1;
            }
            finally
            {
                reader.Dispose();
            }
        }

        private static int LmuDoctor()
        {
            var install = ProtonSupport.Locate();
            Console.WriteLine(ProtonSupport.Describe(install));
            var segments = ProtonSupport.WineSegments();
            Console.WriteLine($"Wine shared memory segments in /dev/shm: {segments.Count}");
            foreach (var segment in segments.Take(8))
            {
                Console.WriteLine($"  {Path.GetFileName(segment)} ({new FileInfo(segment).Length} bytes)");
            }
            return 0;
        }

        private static int EngineerTest()
        {
            var missing = 0;
            var messages = 0;
            EngineerSpeak report = (clips, description, urgent) =>
            {
                messages++;
                Console.WriteLine($"  {description}{(urgent ? "  [urgent]" : string.Empty)}");
                Console.WriteLine($"    clips: {string.Join(" + ", clips)}");
                // Resolve every clip against the installed pack so a path that does not
                // exist fails the test instead of only failing silently in the window.
                foreach (var clip in clips)
                {
                    if (AudioOutput.FindClip(LanguagePacks.ActiveSoundsDirectory, clip) == null)
                    {
                        missing++;
                        Console.WriteLine($"    ** MISSING {clip} **");
                    }
                }
                return true;
            };
            var engineer = new RaceEngineer(report);

            Console.WriteLine($"sound pack: {LanguagePacks.ActiveSoundsDirectory}");
            Console.WriteLine("synthetic race: 10 laps, P5 then P4, cold then hot tyres, fuel burn, gaps, session time");

            var at = DateTime.Now;
            var frames = 2L;
            var cold = new[] { 45f, 47f, 43f, 44f };
            var warm = new[] { 88f, 91f, 79f, 81f };
            var hot = new[] { 120f, 118f, 84f, 86f };

            // Lap 1 announces the green flag, the first lap time and the cold tyres.
            engineer.OnSnapshot(Frame(frames++, "race", speed: 50, position: 5, lap: 0, maxLaps: 10,
                fuel: 50, tyres: cold, sessionRemaining: 610, at: at));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 220, position: 5, lap: 1, maxLaps: 10,
                fuel: 50, lapTime: 101.2, tyres: cold, sessionRemaining: 605, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 210, position: 4, lap: 2, maxLaps: 10,
                fuel: 45, lapTime: 100.4, gapAhead: 1.2, tyres: warm, sessionRemaining: 595, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 212, position: 4, lap: 3, maxLaps: 10,
                fuel: 40, lapTime: 101.8, gapAhead: 1.6, tyres: warm, sessionRemaining: 500, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 208, position: 4, lap: 4, maxLaps: 10,
                fuel: 35, lapTime: 101.0, gapAhead: 2.2, tyres: warm, sessionRemaining: 400, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 211, position: 4, lap: 5, maxLaps: 10,
                fuel: 30, lapTime: 100.2, gapAhead: 3.0, tyres: warm, sessionRemaining: 300, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 209, position: 4, lap: 6, maxLaps: 10,
                fuel: 25, lapTime: 100.6, gapAhead: 3.4, tyres: warm, sessionRemaining: 200, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 211, position: 4, lap: 7, maxLaps: 10,
                fuel: 20, lapTime: 99.9, gapAhead: 4.2, tyres: hot, sessionRemaining: 120, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 210, position: 4, lap: 8, maxLaps: 10,
                fuel: 12, lapTime: 101.5, gapAhead: 5.2, tyres: warm, sessionRemaining: 60, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 205, position: 4, lap: 9, maxLaps: 10,
                fuel: 10, lapTime: 100.9, gapAhead: 6.1, tyres: warm, sessionRemaining: 30, flag: 6,
                at: at += TimeSpan.FromSeconds(2)));

            // Gaps are reported periodically, with the trend since the last report.
            engineer.OnSnapshot(Frame(frames++, "race", speed: 220, position: 4, lap: 9, maxLaps: 10,
                fuel: 9, gapAhead: 6.4, tyres: warm, sessionRemaining: 24, at: at += TimeSpan.FromSeconds(30)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 220, position: 4, lap: 9, maxLaps: 10,
                fuel: 9, gapAhead: 7.2, tyres: warm, sessionRemaining: 18, penalties: 1,
                at: at += TimeSpan.FromSeconds(35)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 60, position: 4, lap: 9, maxLaps: 10,
                fuel: 9, tyres: warm, sessionRemaining: 12, inPits: true, at: at += TimeSpan.FromSeconds(10)));

            // Yellow flags and the finish: LMU publishes the full-course state, local
            // sector flags and a session phase in the buffers, so exercise those clips.
            Console.WriteLine("flags and finish:");
            engineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 8, tyres: warm, yellowFlag: 1, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 8, tyres: warm, yellowFlag: 0, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 8, tyres: warm, sectorFlags: new sbyte[] { 1, 0, 0 }, at: at += TimeSpan.FromSeconds(2)));
            engineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 10, maxLaps: 10,
                fuel: 8, tyres: warm, gamePhase: 8, finished: true, at: at += TimeSpan.FromSeconds(2)));

            // Cars alongside: two frames to confirm the overlap, then the clear.
            Console.WriteLine("spotter:");
            var spotterEngineer = new RaceEngineer(report);
            var leftCar = new[]
            {
                new OpponentSnapshot
                {
                    Id = 7, Position = 5, Laps = 9, LapDistance = 1200,
                    BestLapTimeSeconds = 100.5, HasWorldPosition = true, WorldX = 2.6, WorldZ = -0.4,
                },
            };
            var bothCars = new[]
            {
                leftCar[0],
                new OpponentSnapshot
                {
                    Id = 8, Position = 6, Laps = 9, LapDistance = 1210,
                    BestLapTimeSeconds = 100.8, HasWorldPosition = true, WorldX = -2.6, WorldZ = -0.4,
                },
            };
            var farCar = new[]
            {
                new OpponentSnapshot
                {
                    Id = 10, Position = 8, Laps = 9, LapDistance = 300,
                    BestLapTimeSeconds = 101.5, HasWorldPosition = true, WorldX = 400, WorldZ = 400,
                },
            };
            var spotterAt = DateTime.Now;
            for (var i = 0; i < 2; i++)
            {
                spotterEngineer.OnSnapshot(Frame(frames++, "race", speed: 150, position: 4, lap: 3, maxLaps: 20,
                    fuel: 30, tyres: warm, opponents: leftCar, hasWorld: true, at: spotterAt += TimeSpan.FromMilliseconds(400)));
            }
            for (var i = 0; i < 2; i++)
            {
                spotterEngineer.OnSnapshot(Frame(frames++, "race", speed: 150, position: 4, lap: 3, maxLaps: 20,
                    fuel: 30, tyres: warm, opponents: bothCars, hasWorld: true, at: spotterAt += TimeSpan.FromMilliseconds(400)));
            }
            for (var i = 0; i < 2; i++)
            {
                spotterEngineer.OnSnapshot(Frame(frames++, "race", speed: 150, position: 4, lap: 3, maxLaps: 20,
                    fuel: 30, tyres: warm, opponents: farCar, hasWorld: true,
                    at: spotterAt += TimeSpan.FromMilliseconds(700)));
            }

            // Sectors and fastest lap: two new bests, the second with both sectors faster.
            Console.WriteLine("sectors and fastest lap in the race:");
            var lapEngineer = new RaceEngineer(report);
            var slowerOpponent = new[]
            {
                new OpponentSnapshot { Id = 9, Position = 2, Laps = 3, BestLapTimeSeconds = 101.0 },
            };
            var lapAt = DateTime.Now;
            lapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 1, maxLaps: 20,
                fuel: 40, lapTime: 101.0, tyres: warm, at: lapAt));
            lapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 2, maxLaps: 20,
                fuel: 39, lapTime: 100.5, lastSector1: 28.5, lastSector2: 31.5, opponents: slowerOpponent,
                tyres: warm, at: lapAt += TimeSpan.FromSeconds(2)));
            lapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 3, maxLaps: 20,
                fuel: 38, lapTime: 100.0, lastSector1: 28.0, lastSector2: 31.0, opponents: slowerOpponent,
                tyres: warm, at: lapAt += TimeSpan.FromSeconds(2)));

            // LMU races are timed: no lap limit, so laps remaining and the last lap have to
            // come from the session clock and the average lap time.
            Console.WriteLine("timed race (no lap limit, like LMU):");
            var timedEngineer = new RaceEngineer(report);
            var timedAt = DateTime.Now;
            timedEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 1, maxLaps: 0,
                fuel: 40, lapTime: 100.0, tyres: warm, sessionRemaining: 600, at: timedAt));
            timedEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 2, maxLaps: 0,
                fuel: 32, lapTime: 100.0, tyres: warm, sessionRemaining: 480, at: timedAt += TimeSpan.FromSeconds(2)));
            timedEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 3, maxLaps: 0,
                fuel: 24, lapTime: 100.0, tyres: warm, sessionRemaining: 380, at: timedAt += TimeSpan.FromSeconds(2)));
            timedEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 4, maxLaps: 0,
                fuel: 16, lapTime: 100.0, tyres: warm, sessionRemaining: 95, at: timedAt += TimeSpan.FromSeconds(2)));
            timedEngineer.Report(EngineerReport.SessionTime, timedAt);

            Console.WriteLine("on-demand reports (the window's Ask the engineer buttons):");
            engineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 8, gapAhead: 7.2, gapBehind: 3.4, tyres: warm, at: at += TimeSpan.FromSeconds(2)));
            engineer.Report(EngineerReport.Gap, at);
            engineer.Report(EngineerReport.Fuel, at);
            engineer.Report(EngineerReport.Tyres, at);
            engineer.Report(EngineerReport.SessionTime, at);

            // Regressions for the calls that were wrong: the leader's last lap spoken as
            // the player's, fumes called on a tank with two laps in it, and a gap trend
            // played after the gap instead of as its lead-in.
            Console.WriteLine("regressions:");
            var failures = 0;
            void Check(bool passed, string what)
            {
                Console.WriteLine($"  {(passed ? "ok  " : "FAIL")} {what}");
                if (!passed)
                {
                    failures++;
                }
            }

            var lapCalls = new List<string>();
            var lapped = new RaceEngineer((clips, description, urgent) =>
            {
                lapCalls.Add(description);
                return true;
            });
            var leaderOnLastLap = new[]
            {
                new OpponentSnapshot { Id = 1, Position = 1, Laps = 9 },
            };
            var lappedAt = DateTime.Now;
            lapped.OnSnapshot(Frame(frames++, "race", speed: 200, position: 6, lap: 6, maxLaps: 10,
                fuel: 20, opponents: leaderOnLastLap, at: lappedAt));
            lapped.OnSnapshot(Frame(frames++, "race", speed: 200, position: 6, lap: 7, maxLaps: 10,
                fuel: 16, opponents: leaderOnLastLap, at: lappedAt += TimeSpan.FromSeconds(2)));
            lapped.OnSnapshot(Frame(frames++, "race", speed: 200, position: 6, lap: 8, maxLaps: 10,
                fuel: 12, opponents: leaderOnLastLap, at: lappedAt += TimeSpan.FromSeconds(2)));
            Check(!lapCalls.Any(call => call.Contains("last lap")),
                "no last lap call while only the leader has started its final lap");
            lapped.OnSnapshot(Frame(frames++, "race", speed: 200, position: 6, lap: 9, maxLaps: 10,
                fuel: 8, opponents: leaderOnLastLap, at: lappedAt += TimeSpan.FromSeconds(2)));
            Check(lapCalls.Any(call => call.Contains("last lap")),
                "last lap call when the player starts its own final lap");

            var timedCalls = new List<string>();
            var timedLap = new RaceEngineer((clips, description, urgent) =>
            {
                timedCalls.Add(description);
                return true;
            });
            var clockAt = DateTime.Now;
            timedLap.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 1, maxLaps: 0,
                fuel: 30, lapTime: 100.0, sessionRemaining: 300, at: clockAt));
            timedLap.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 2, maxLaps: 0,
                fuel: 26, lapTime: 100.0, sessionRemaining: 240, at: clockAt += TimeSpan.FromSeconds(2)));
            timedCalls.Clear();
            timedLap.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 2, maxLaps: 0,
                fuel: 25, lapTime: 100.0, sessionRemaining: 95, at: clockAt += TimeSpan.FromSeconds(20)));
            Check(!timedCalls.Any(call => call.Contains("last lap")),
                "no timed last lap call mid-lap when the clock drops below a lap");
            timedLap.OnSnapshot(Frame(frames++, "race", speed: 200, position: 3, lap: 3, maxLaps: 0,
                fuel: 22, lapTime: 100.0, sessionRemaining: 90, at: clockAt += TimeSpan.FromSeconds(80)));
            Check(timedCalls.Any(call => call.Contains("last lap")),
                "timed last lap call at the player's own lap start");

            var fuelCalls = new List<string>();
            var fuelEngineer = new RaceEngineer((clips, description, urgent) =>
            {
                fuelCalls.Add(description);
                return true;
            });
            var fuelAt = DateTime.Now;
            fuelEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 8, maxLaps: 10,
                fuel: 12, at: fuelAt));
            fuelEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 8, at: fuelAt += TimeSpan.FromSeconds(100)));
            Check(!fuelCalls.Any(call => call.Contains("running out") || call.Contains("fuel tight")),
                "two laps of fuel on the last lap is neither fumes nor tight");
            fuelEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 9, maxLaps: 10,
                fuel: 2, at: fuelAt += TimeSpan.FromSeconds(10)));
            Check(fuelCalls.Any(call => call.Contains("running out")),
                "fumes call once the tank is under a lap");

            var gapCalls = new List<List<string>>();
            var gapEngineer = new RaceEngineer((clips, description, urgent) =>
            {
                gapCalls.Add(new List<string>(clips));
                return true;
            });
            var gapAt = DateTime.Now;
            gapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 4, maxLaps: 10,
                fuel: 30, gapAhead: 5.0, at: gapAt));
            gapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 4, maxLaps: 10,
                fuel: 30, gapAhead: 5.0, at: gapAt += TimeSpan.FromSeconds(10)));
            gapEngineer.OnSnapshot(Frame(frames++, "race", speed: 200, position: 4, lap: 4, maxLaps: 10,
                fuel: 30, gapAhead: 3.0, at: gapAt += TimeSpan.FromSeconds(30)));
            var trend = gapCalls.Count == 0 ? null : gapCalls[^1];
            Check(trend != null
                  && trend[0] == "voice/timings/gap_in_front_decreasing"
                  && trend.Contains("voice/timings/seconds")
                  && !trend.Contains("voice/timings/gap_in_front_is_now"),
                "a gap trend is the lead-in to the number, said once");

            Console.WriteLine($"{messages} messages, {missing} missing clips, {failures} failed checks");
            return missing == 0 && failures == 0 ? 0 : 1;
        }

        private static TelemetrySnapshot Frame(long frames, string session, float speed, uint position,
            uint lap, int maxLaps, float fuel, double lapTime = 0, int flag = 0, int penalties = 0,
            double gapAhead = -1, double gapBehind = -1, double sessionRemaining = 0,
            bool inPits = false, float[] tyres = null, DateTime? at = null,
            OpponentSnapshot[] opponents = null, bool hasWorld = false,
            sbyte yellowFlag = 0, byte gamePhase = 5, sbyte[] sectorFlags = null,
            double lastSector1 = 0, double lastSector2 = 0, bool finished = false,
            float[] wear = null) => new TelemetrySnapshot
        {
            Frames = frames,
            SessionLabel = session,
            SpeedKmh = speed,
            Position = position,
            Lap = lap,
            MaxLaps = maxLaps,
            FuelPercent = fuel,
            FuelLitres = fuel,
            LastLapTimeSeconds = lapTime,
            Flag = flag,
            Penalties = penalties,
            GapAheadSeconds = gapAhead,
            GapBehindSeconds = gapBehind,
            SessionTimeRemaining = sessionRemaining,
            InPits = inPits,
            TyreCelsius = tyres,
            Opponents = opponents ?? Array.Empty<OpponentSnapshot>(),
            HasWorldPosition = hasWorld,
            YellowFlagState = yellowFlag,
            GamePhase = gamePhase,
            SectorFlags = sectorFlags,
            LastSector1Seconds = lastSector1,
            LastSector2Seconds = lastSector2,
            Finished = finished,
            TyreWearPercent = wear,
            ReceivedAt = at ?? DateTime.Now,
        };

        private static int SetupLmu()
        {
            try
            {
                var progress = new Progress<string>(Console.WriteLine);
                var result = ProtonSupport.SetupAsync(progress).GetAwaiter().GetResult();
                Console.WriteLine(result);
                return 0;
            }
            catch (Exception error)
            {
                Console.WriteLine($"LMU setup failed: {error.Message}");
                return 2;
            }
        }

        private static int InstallLmuPlugin(bool waitForGameExit)
        {
            try
            {
                var progress = new Progress<string>(Console.WriteLine);
                var result = ProtonSupport.InstallWinePluginAsync(progress, waitForGameExit)
                    .GetAwaiter().GetResult();
                Console.WriteLine(result);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"plugin install failed: {error.Message}");
                return 1;
            }
        }

        private static int AudioTest()
        {
            Console.WriteLine($"audio player: {AudioOutput.Player ?? "none found"}");
            AudioOutput.Volume = 0.25;
            Console.WriteLine($"volume: {AudioOutput.Volume:0.00}");
            Console.WriteLine($"sounds: {LanguagePacks.ActiveSoundsDirectory}");
            var clip = AudioOutput.FindClip(LanguagePacks.ActiveSoundsDirectory, "voice/acknowledge/radio_check");
            if (clip == null)
            {
                Console.Error.WriteLine("no radio_check clip in the installed sound pack");
                return 1;
            }

            Console.WriteLine($"playing {clip}");
            var exitCode = AudioOutput.PlayAndWait(clip);
            Console.WriteLine($"player exit code: {exitCode}");

            // Exercise the start/stop engine used by the Start and Stop buttons.
            AudioOutput.Start();
            var queued = AudioOutput.Play(clip);
            Console.WriteLine($"engine running={AudioOutput.Running}, queued={queued}");
            System.Threading.Thread.Sleep(1500);

            // The spotter uses the urgent path: it jumps the queue and cuts off the clip
            // that is playing, so a "car left" is never heard after the corner.
            var spotterClip = AudioOutput.FindClip(LanguagePacks.ActiveSoundsDirectory, "voice/spotter/car_left");
            if (spotterClip == null)
            {
                Console.Error.WriteLine("no spotter/car_left clip in the installed sound pack");
            }
            else
            {
                var urgent = AudioOutput.PlayUrgentFiles(new[] { spotterClip });
                Console.WriteLine($"urgent spotter clip queued={urgent}, still running={AudioOutput.Running}");
                System.Threading.Thread.Sleep(1500);
            }

            AudioOutput.Stop();
            Console.WriteLine($"engine running after stop={AudioOutput.Running}");

            return exitCode == 0 && spotterClip != null && !AudioOutput.Running ? 0 : 1;
        }

        private static int PrintPacks()
        {
            try
            {
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
                var states = PackDownloads.CheckAsync(null, timeout.Token).GetAwaiter().GetResult();
                Console.WriteLine($"language: {LanguagePacks.ActiveLanguage}");
                foreach (var state in states)
                {
                    Console.WriteLine($"  {state.Kind}: installed {state.Installed}, latest {state.Latest}");
                    Console.WriteLine($"      {state.StatusText()}");
                    if (state.DownloadUrl != null)
                    {
                        Console.WriteLine($"      next: {state.DownloadUrl}");
                    }
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"pack check failed: {error.Message}");
                return 1;
            }
        }

        private static int DownloadPack(PackKind kind)
        {
            try
            {
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(30));
                var states = PackDownloads.CheckAsync(null, timeout.Token).GetAwaiter().GetResult();
                var state = states.First(s => s.Kind == kind);
                Console.WriteLine(state.StatusText());
                if (!state.CanDownload)
                {
                    Console.WriteLine("nothing to download");
                    return 0;
                }

                var progress = new Progress<(string Message, double Fraction)>(report => Console.WriteLine(report.Message));
                var updated = PackDownloads.DownloadAsync(state, progress, timeout.Token).GetAwaiter().GetResult();
                Console.WriteLine($"{updated.Label}: {updated.StatusText()}");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"download failed: {error.Message}");
                return 1;
            }
        }

        private static int InstallPack(PackKind kind, string zipPath, double version)
        {
            try
            {
                PackDownloads.InstallZip(zipPath, kind, version);
                Console.WriteLine($"installed {PackDownloads.Label(kind)} from {zipPath}");
                Console.WriteLine($"  installed version now {PackDownloads.InstalledVersion(kind)}");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"install failed: {error.Message}");
                return 1;
            }
        }

        private static int InstallLanguage(string zipPath)
        {
            try
            {
                var progress = new Progress<string>(message => Console.WriteLine(message));
                var installed = LanguagePacks.InstallZip(zipPath, null, progress);
                Console.WriteLine($"installed: {installed.Describe()}");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"install failed: {error.Message}");
                return 1;
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("CrewChiefV4 Linux port (upstream telemetry core on .NET 8)");
            Console.WriteLine();
            Console.WriteLine("  --port <udp port>   port to listen on (default 5606)");
            Console.WriteLine("  --duration <secs>   exit after this long (default: run until Ctrl-C)");
            Console.WriteLine("  --lmu-selftest      write rF2/LMU shaped buffers to /dev/shm and read them back");
            Console.WriteLine("  --lmu-dump          decode the live LMU buffers once and show the engineer's view");
            Console.WriteLine("  --keep              keep those self-test buffers (default: delete them)");
            Console.WriteLine("  --languages         list installed and downloadable voice pack languages");
            Console.WriteLine("  --install-language <zip>  install a crew chief voice/language pack");
            Console.WriteLine("  --packs             check sound pack / driver names / personalisations");
            Console.WriteLine("  --download-pack <kind>  download the next update for a pack");
            Console.WriteLine("  --audio-test        play a radio check clip through the Linux audio backend");
            Console.WriteLine("  --lmu-doctor        check the LMU install, Proton prefix and shared memory exports");
            Console.WriteLine("  --install-lmu-plugin [--wait]  install the Wine shared memory plugin into LMU");
            Console.WriteLine("  --lmu-setup           close LMU, install and enable the plugin in one go");
            Console.WriteLine("  --engineer-test       replay synthetic telemetry and every engineer clip through the pack");
            Console.WriteLine("  --install-pack <kind> <zip> [version]  install a pack zip");
            Console.WriteLine();
            Console.WriteLine("In AMS2 / Project CARS 2: Options -> System -> UDP Frequency, and set");
            Console.WriteLine("UDP Protocol Version to 'Project CARS 2'.");
        }
    }
}
