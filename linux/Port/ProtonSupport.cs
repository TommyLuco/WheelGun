using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// The LMU side of running under Proton.
    ///
    /// Wine keeps Windows named mappings inside the prefix as random /dev/shm/u0-Shm_*
    /// files, so a native Linux process cannot find them by name. The game therefore needs a
    /// plugin that creates POSIX shared memory with stable names: the Wine fork of
    /// rFactor2SharedMemoryMapPlugin, or a bridge. This class finds the Steam install and
    /// prefix, reports what is missing, and can install the Wine plugin.
    /// </summary>
    public static class ProtonSupport
    {
        public const int LMUAppId = 2399420;
        public const string WinePluginUrl =
            "https://raw.githubusercontent.com/schlegp/rF2SharedMemoryMapPlugin_Wine/master/build/rFactor2SharedMemoryMapPlugin64_Wine.dll";

        /// <summary>The DLL name LMU's plugin list expects; the fork is renamed on install.</summary>
        public const string InstalledPluginName = "rFactor2SharedMemoryMapPlugin64.dll";

        public sealed class LmuInstall
        {
            public string GameDirectory;
            public string PluginsDirectory;
            public string PlayerDirectory;
            public string ConfigPath;
            public string PrefixPath;

            public bool Found => GameDirectory != null;
        }

        public static LmuInstall Locate()
        {
            foreach (var library in SteamLibraries())
            {
                var game = Path.Combine(library, "steamapps", "common", "Le Mans Ultimate");
                if (!Directory.Exists(game))
                {
                    continue;
                }

                var player = Path.Combine(game, "UserData", "player");
                return new LmuInstall
                {
                    GameDirectory = game,
                    PluginsDirectory = Path.Combine(game, "Plugins"),
                    PlayerDirectory = player,
                    ConfigPath = Path.Combine(player, "CustomPluginVariables.JSON"),
                    PrefixPath = Path.Combine(library, "steamapps", "compatdata", LMUAppId.ToString(), "pfx"),
                };
            }
            return new LmuInstall();
        }

        public static bool GameRunning() => FindGamePids().Count > 0;

        private static List<int> FindGamePids()
        {
            var pids = new List<int>();
            try
            {
                foreach (var process in Process.GetProcesses())
                {
                    try
                    {
                        var name = process.ProcessName;
                        if (name.Contains("Le Mans", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("LMU", StringComparison.OrdinalIgnoreCase))
                        {
                            pids.Add(process.Id);
                        }
                    }
                    catch (Exception)
                    {
                        // process went away or is not ours
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                // process enumeration unavailable
            }
            return pids;
        }

        private static void SendSignal(int pid, string signal)
        {
            try
            {
                var kill = Process.Start(new ProcessStartInfo("/bin/kill")
                {
                    UseShellExecute = false,
                    ArgumentList = { "-" + signal, pid.ToString() },
                });
                kill?.WaitForExit(2000);
                kill?.Dispose();
            }
            catch (Exception)
            {
                // the process may already be gone
            }
        }

        /// <summary>
        /// Closes a running LMU so its config and Plugins folder can be changed. Sends SIGTERM
        /// first (Proton exits cleanly) and only escalates if the game ignores it for 20 seconds.
        /// </summary>
        public static async Task<bool> CloseGameAsync(
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (!GameRunning())
            {
                progress?.Report("Le Mans Ultimate is not running.");
                return false;
            }

            progress?.Report("Closing Le Mans Ultimate…");
            foreach (var pid in FindGamePids())
            {
                SendSignal(pid, "TERM");
            }
            for (var i = 0; i < 40 && GameRunning(); i++)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            if (GameRunning())
            {
                progress?.Report("Le Mans Ultimate did not close; asking it again…");
                foreach (var pid in FindGamePids())
                {
                    SendSignal(pid, "KILL");
                }
                for (var i = 0; i < 10 && GameRunning(); i++)
                {
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                }
            }

            var closed = !GameRunning();
            progress?.Report(closed ? "Le Mans Ultimate closed." : "Le Mans Ultimate is still running.");
            return closed;
        }

        /// <summary>One-shot LMU compatibility setup: close the game, install and enable the plugin.</summary>
        public static async Task<string> SetupAsync(
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            var closed = await CloseGameAsync(progress, cancellationToken).ConfigureAwait(false);
            if (GameRunning())
            {
                throw new InvalidOperationException("Le Mans Ultimate is still running; close it and try again");
            }

            var installed = await InstallWinePluginAsync(progress, waitForGameExit: true, cancellationToken)
                .ConfigureAwait(false);
            return installed
                + (closed ? " Le Mans Ultimate was closed for this." : string.Empty)
                + " Start Le Mans Ultimate again and press Start Crew Chief; if no telemetry arrives, turn on Settings → Gameplay → Extra → Enable plugins.";
        }

        /// <summary>Which shared memory exports exist right now, by buffer name.</summary>
        public static List<string> ExportedBuffers()
        {
            var names = new[]
            {
                rF2SharedMemory.LMUConstants.MM_TELEMETRY_FILE_NAME,
                rF2SharedMemory.LMUConstants.MM_SCORING_FILE_NAME,
                rF2SharedMemory.LMUConstants.MM_RULES_FILE_NAME,
                rF2SharedMemory.LMUConstants.MM_EXTENDED_FILE_NAME,
            };
            return rF2SharedMemory.SharedMemoryFiles.ExportedNames(names)
                .Select(Path.GetFileName)
                .ToList();
        }

        /// <summary>Files in /dev/shm that look like Wine shared memory segments.</summary>
        public static List<string> WineSegments()
        {
            try
            {
                return Directory.EnumerateFiles("/dev/shm")
                    .Where(path =>
                    {
                        var name = Path.GetFileName(path);
                        return name.StartsWith("u0-Shm_", StringComparison.Ordinal)
                               || name.Contains("SMMP", StringComparison.Ordinal)
                               || name.Equals("LMU_Data", StringComparison.Ordinal);
                    })
                    .OrderBy(path => path)
                    .ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        public static List<string> PluginFiles(LmuInstall install)
        {
            if (!Directory.Exists(install.PluginsDirectory))
            {
                return new List<string>();
            }
            return Directory.EnumerateFiles(install.PluginsDirectory, "*.dll")
                .Select(Path.GetFileName)
                .OrderBy(name => name)
                .ToList();
        }

        /// <summary>Whether CustomPluginVariables.JSON enables a shared memory plugin.</summary>
        public static bool PluginEnabled(LmuInstall install)
        {
            try
            {
                if (!File.Exists(install.ConfigPath))
                {
                    return false;
                }

                var root = ParseConfig(File.ReadAllText(install.ConfigPath));
                if (root == null)
                {
                    return false;
                }

                foreach (var property in root.Properties())
                {
                    if (!property.Name.Contains("SharedMemoryMapPlugin", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (property.Value is JObject entry)
                    {
                        var enabled = entry[" Enabled"] ?? entry["Enabled"];
                        return enabled != null && enabled.ToString() == "1";
                    }
                }
            }
            catch (Exception)
            {
                // unreadable config
            }
            return false;
        }

        public static string Describe(LmuInstall install)
        {
            if (!install.Found)
            {
                return "Le Mans Ultimate was not found in any Steam library.";
            }

            var plugins = PluginFiles(install);
            var exported = ExportedBuffers();
            var lines = new List<string>
            {
                $"game:   {install.GameDirectory}",
                $"prefix: {install.PrefixPath}",
                $"plugins folder: {(Directory.Exists(install.PluginsDirectory) ? install.PluginsDirectory : "missing")}",
                $"plugin dlls: {(plugins.Count == 0 ? "none" : string.Join(", ", plugins))}",
                $"plugin enabled in config: {(PluginEnabled(install) ? "yes" : "no")}",
                $"buffers exported to /dev/shm: {(exported.Count == 0 ? "none" : string.Join(", ", exported))}",
            };

            if (GameRunning())
            {
                lines.Add("Le Mans Ultimate is running.");
            }
            if (exported.Count == 0)
            {
                lines.Add("No LMU buffers are visible to Linux. Under Proton a Windows plugin's named mappings stay inside the prefix as random /dev/shm/u0-Shm_* files, so they cannot be opened by name.");
                lines.Add($"Install the Wine plugin with: ./crewchief-linux --install-lmu-plugin (or a bridge), then enable plugins in LMU: Settings → Gameplay → Extra → Enable plugins, and restart the game.");
            }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Downloads the Wine fork of the rF2 shared memory plugin into the game's Plugins
        /// folder and enables it in CustomPluginVariables.JSON. Refuses while the game runs.
        /// </summary>
        public static async Task<string> InstallWinePluginAsync(
            IProgress<string> progress = null,
            bool waitForGameExit = false,
            CancellationToken cancellationToken = default)
        {
            var install = Locate();
            if (!install.Found)
            {
                throw new InvalidOperationException("Le Mans Ultimate is not installed in a Steam library");
            }
            if (GameRunning())
            {
                if (!waitForGameExit)
                {
                    throw new InvalidOperationException(
                        "close Le Mans Ultimate before installing the plugin, or pass --wait to wait for it");
                }

                progress?.Report("waiting for Le Mans Ultimate to exit…");
                while (GameRunning())
                {
                    await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
                }
                progress?.Report("Le Mans Ultimate closed; installing…");
            }

            Directory.CreateDirectory(install.PluginsDirectory);
            var target = Path.Combine(install.PluginsDirectory, InstalledPluginName);
            if (File.Exists(target))
            {
                var backup = target + ".bak";
                File.Copy(target, backup, overwrite: true);
                progress?.Report($"backed up existing plugin to {Path.GetFileName(backup)}");
            }

            progress?.Report("downloading the Wine build of rFactor2SharedMemoryMapPlugin…");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                var bytes = await http.GetByteArrayAsync(WinePluginUrl).ConfigureAwait(false);
                if (bytes.Length < 1024 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    throw new InvalidOperationException("downloaded file is not a Windows DLL");
                }
                await File.WriteAllBytesAsync(target, bytes).ConfigureAwait(false);
                progress?.Report($"installed {InstalledPluginName} ({bytes.Length} bytes)");
            }

            EnablePlugin(install);
            return $"Plugin installed in {install.PluginsDirectory}. " +
                   "Enable it in LMU (Settings → Gameplay → Extra → Enable plugins) and restart the game; " +
                   "the buffers then appear in /dev/shm and Crew Chief can read them.";
        }

        private static void EnablePlugin(LmuInstall install)
        {
            Directory.CreateDirectory(install.PlayerDirectory);
            JObject root;
            try
            {
                root = File.Exists(install.ConfigPath)
                    ? ParseConfig(File.ReadAllText(install.ConfigPath))
                    : null;
            }
            catch (Exception)
            {
                root = null;
            }
            root ??= new JObject();

            var entry = root[InstalledPluginName] as JObject ?? new JObject();
            entry[" Enabled"] = 1;
            entry["Enabled"] = 1;
            entry["EnableDirectMemoryAccess"] ??= 0;
            entry["DedicatedServerMapGlobally"] ??= 0;
            root[InstalledPluginName] = entry;

            if (File.Exists(install.ConfigPath))
            {
                File.Copy(install.ConfigPath, install.ConfigPath + ".bak", overwrite: true);
            }
            File.WriteAllText(install.ConfigPath, root.ToString());
        }

        private static JObject ParseConfig(string text)
        {
            var trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed == "null")
            {
                return null;
            }
            return JObject.Parse(trimmed);
        }

        private static IEnumerable<string> SteamLibraries()
        {
            var roots = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".steam", "steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".var", "app",
                    "com.valvesoftware.Steam", ".local", "share", "Steam"),
            };

            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }
                yield return root;

                var folders = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(folders))
                {
                    continue;
                }
                foreach (Match match in Regex.Matches(File.ReadAllText(folders), "\"path\"\\s+\"([^\"]+)\""))
                {
                    var path = match.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(path))
                    {
                        yield return path;
                    }
                }
            }
        }
    }
}
