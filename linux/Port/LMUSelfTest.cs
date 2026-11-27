using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using CrewChiefV4.rFactor2;
using rF2SharedMemory;
using rF2SharedMemory.LMUData;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Verifies the LMU path without the game: writes rF2 SMMP shaped buffers, byte for byte
    /// with the layouts upstream uses, into the /dev/shm files the Wine plugin exports, then
    /// reads them back through the ported reader.
    /// </summary>
    public static class LMUSelfTest
    {
        public static int Run(bool cleanUp = true)
        {
            var dir = SharedMemoryFiles.Directory;
            Console.WriteLine($"LMU self-test: fixtures in {dir}");
            Console.WriteLine($"  telemetry {Marshal.SizeOf<rF2Telemetry>()} (expect {LMUConstants.MM_TELEMETRY_STRUCT_SIZE})");
            Console.WriteLine($"  scoring   {Marshal.SizeOf<rF2Scoring>()} (expect {LMUConstants.MM_SCORING_STRUCT_SIZE})");
            Console.WriteLine($"  rules     {Marshal.SizeOf<rF2Rules>()} (expect {LMUConstants.MM_RULES_STRUCT_SIZE})");
            Console.WriteLine($"  extended  {Marshal.SizeOf<rF2Extended>()} (expect {LMUConstants.MM_EXTENDED_STRUCT_SIZE})");

            var written = new List<string>();
            try
            {
                written.AddRange(WriteSet(new[]
                {
                    LMUConstants.MM_TELEMETRY_FILE_NAME,
                    LMUConstants.MM_SCORING_FILE_NAME,
                    LMUConstants.MM_RULES_FILE_NAME,
                    LMUConstants.MM_EXTENDED_FILE_NAME,
                }));

                if (!Reports("LMU names"))
                {
                    return 1;
                }

                // The same layouts are exported under rFactor 2's names by the Wine plugin.
                foreach (var path in written)
                {
                    File.Delete(path);
                }
                written.Clear();

                written.AddRange(WriteSet(new[]
                {
                    "$rFactor2SMMP_Telemetry$",
                    "$rFactor2SMMP_Scoring$",
                    "$rFactor2SMMP_Rules$",
                    "$rFactor2SMMP_Extended$",
                }));

                if (!Reports("legacy rFactor 2 names"))
                {
                    return 1;
                }

                Console.WriteLine("PASS: LMU shared memory decoded under both naming schemes");
                return 0;
            }
            finally
            {
                if (cleanUp)
                {
                    foreach (var path in written)
                    {
                        try { File.Delete(path); } catch { /* best effort */ }
                    }
                }
            }
        }

        private static bool Reports(string label)
        {
            var reader = new LMUSharedMemoryReader();
            try
            {
                if (reader.ReadGameData(false) is not RF2_LMUSharedMemoryReader.RF2_LMUStructWrapper data)
                {
                    Console.WriteLine($"FAIL ({label}): reader returned no data");
                    return false;
                }

                var snapshot = LMUSession.Decode(data, 1);
                Console.WriteLine($"decoded ({label}): speed {snapshot.SpeedKmh:0.0} km/h, gear {snapshot.Gear}, " +
                                  $"rpm {snapshot.Rpm:0}, fuel {snapshot.FuelLitres:0.0} l, " +
                                  $"position {snapshot.Position}, lap {snapshot.Lap}, session {snapshot.SessionLabel}");

                var ok = Math.Abs(snapshot.SpeedKmh - 180f) < 0.5f
                         && snapshot.Gear == 4
                         && Math.Abs(snapshot.Rpm - 6700f) < 1f
                         && Math.Abs(snapshot.FuelLitres - 42f) < 0.01f
                         && snapshot.Position == 3
                         && snapshot.Lap == 7
                         && snapshot.SessionLabel == "race";

                if (!ok)
                {
                    Console.WriteLine($"FAIL ({label}): decoded values do not match the fixture");
                }
                return ok;
            }
            finally
            {
                reader.Dispose();
            }
        }

        private static IEnumerable<string> WriteSet(string[] names)
        {
            var fixtures = new Dictionary<string, byte[]>
            {
                ["Telemetry"] = Telemetry(),
                ["Scoring"] = Scoring(),
                ["Rules"] = Rules(),
                ["Extended"] = Extended(),
            };

            foreach (var name in names)
            {
                var suffix = name.Substring(name.IndexOf("SMMP_", StringComparison.Ordinal) + 5).TrimEnd('$');
                yield return Write(name, fixtures[suffix]);
            }
        }

        private static string Write(string name, byte[] bytes)
        {
            var path = SharedMemoryFiles.PathFor(name);
            File.WriteAllBytes(path, bytes);
            Console.WriteLine($"  wrote {name} ({bytes.Length} bytes)");
            return path;
        }

        private static byte[] Telemetry()
        {
            var value = Prepare<rF2Telemetry>();
            value.mVersionUpdateBegin = 1;
            value.mVersionUpdateEnd = 1;
            value.mNumVehicles = 1;
            value.mVehicles[0].mID = 0;
            value.mVehicles[0].mGear = 4;
            value.mVehicles[0].mEngineRPM = 6700;
            value.mVehicles[0].mFuel = 42;
            value.mVehicles[0].mFuelCapacity = 100;
            value.mVehicles[0].mLocalVel.x = 50; // m/s -> 180 km/h
            value.mVehicles[0].mElapsedTime = 12.5;
            return MarshalBytes(value);
        }

        private static byte[] Scoring()
        {
            var value = Prepare<rF2Scoring>();
            value.mVersionUpdateBegin = 1;
            value.mVersionUpdateEnd = 1;
            value.mScoringInfo.mNumVehicles = 1;
            value.mScoringInfo.mSession = 10; // race
            value.mScoringInfo.mCurrentET = 100;
            value.mVehicles[0].mID = 0;
            value.mVehicles[0].mIsPlayer = 1;
            value.mVehicles[0].mPlace = 3;
            value.mVehicles[0].mTotalLaps = 7;
            return MarshalBytes(value);
        }

        private static byte[] Rules()
        {
            var value = Prepare<rF2Rules>();
            value.mVersionUpdateBegin = 1;
            value.mVersionUpdateEnd = 1;
            return MarshalBytes(value);
        }

        private static byte[] Extended()
        {
            var value = Prepare<rF2Extended>();
            value.mVersionUpdateBegin = 1;
            value.mVersionUpdateEnd = 1;
            return MarshalBytes(value);
        }

        private static T Prepare<T>() where T : struct
        {
            object boxed = Activator.CreateInstance<T>();
            InitializeArrays(boxed);
            return (T)boxed;
        }

        /// <summary>Allocates every fixed-size array the marshaller needs; null arrays throw in StructureToPtr.</summary>
        private static void InitializeArrays(object boxed)
        {
            foreach (var field in boxed.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!field.FieldType.IsArray)
                {
                    continue;
                }

                var sizeConst = field.GetCustomAttribute<MarshalAsAttribute>()?.SizeConst ?? 0;
                if (sizeConst <= 0)
                {
                    continue;
                }

                var elementType = field.FieldType.GetElementType();
                var array = Array.CreateInstance(elementType, sizeConst);
                if (!elementType.IsPrimitive && !elementType.IsEnum && elementType != typeof(string))
                {
                    for (var i = 0; i < sizeConst; i++)
                    {
                        var element = Activator.CreateInstance(elementType);
                        InitializeArrays(element);
                        array.SetValue(element, i);
                    }
                }

                field.SetValue(boxed, array);
            }
        }

        private static byte[] MarshalBytes<T>(T value) where T : struct
        {
            var bytes = new byte[Marshal.SizeOf<T>()];
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                Marshal.StructureToPtr(value, handle.AddrOfPinnedObject(), false);
            }
            finally
            {
                handle.Free();
            }
            return bytes;
        }
    }
}
