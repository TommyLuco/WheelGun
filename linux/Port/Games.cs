using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CrewChiefV4.Linux
{
    public sealed class GameEntry
    {
        public string Code;
        public string Name;
        public bool Supported;
        public string Transport;

        public override string ToString() => Name;
    }

    /// <summary>
    /// CrewChief's game list, read from upstream's GameDefinition.csv so the window shows
    /// the same entries as the Windows console. Only the games whose telemetry is ported can
    /// be started; the rest are listed with their real names and explained when selected.
    /// </summary>
    public static class Games
    {
        private static List<GameEntry> cached;

        private static readonly Dictionary<string, string> Supported = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ams2"] = "udp",
            ["ams2_udp"] = "udp",
            ["pcars_2"] = "udp",
            ["pcars2_udp"] = "udp",
            ["lmu"] = "lmu",
        };

        public static string CsvPath
        {
            get
            {
                var local = Path.Combine(AppContext.BaseDirectory, "GameDefinition.csv");
                if (File.Exists(local))
                {
                    return local;
                }

                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                for (var depth = 0; depth < 6 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, "upstream", "CrewChiefV4", "AllGames", "GameDefinition.csv");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                return local;
            }
        }

        public static List<GameEntry> All()
        {
            if (cached != null)
            {
                return cached;
            }

            var games = new List<GameEntry>();
            try
            {
                foreach (var line in File.ReadLines(CsvPath))
                {
                    var fields = line.Split('\t')
                        .Select(field => field.Trim().Trim('"'))
                        .ToArray();
                    if (fields.Length < 14 || fields[0].StartsWith("#") || string.IsNullOrWhiteSpace(fields[0]))
                    {
                        continue;
                    }

                    var code = fields[2];
                    var name = fields[13];
                    if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    games.Add(new GameEntry
                    {
                        Code = code,
                        Name = name,
                        Supported = Supported.TryGetValue(code, out var transport),
                        Transport = transport,
                    });
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"could not read the game list: {error.Message}");
            }

            if (games.Count == 0)
            {
                games.Add(new GameEntry { Code = "ams2", Name = "Automobilista 2", Supported = true, Transport = "udp" });
                games.Add(new GameEntry { Code = "pcars_2", Name = "pCARS2", Supported = true, Transport = "udp" });
                games.Add(new GameEntry { Code = "lmu", Name = "Le Mans Ultimate", Supported = true, Transport = "lmu" });
            }

            cached = games
                .GroupBy(game => game.Code, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderBy(game => game.Supported ? 0 : 1).First())
                .OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return cached;
        }

        public static GameEntry Find(string code) =>
            All().FirstOrDefault(game => string.Equals(game.Code, code, StringComparison.OrdinalIgnoreCase));
    }
}
