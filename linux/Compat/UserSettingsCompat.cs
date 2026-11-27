using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;

namespace CrewChiefV4
{
    /// <summary>
    /// Linux settings store. Upstream reads a Windows settings file through a generated
    /// Settings.Designer.cs proxy; here the same getInt/getString/getBool surface is backed
    /// by ~/.config/crewchief-linux/settings.json (override with CREWCHIEF_SETTINGS).
    /// </summary>
    public class UserSettings
    {
        private static UserSettings instance;

        private readonly Dictionary<string, string> values =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly string path;

        private UserSettings()
        {
            path = Environment.GetEnvironmentVariable("CREWCHIEF_SETTINGS")
                   ?? Path.Combine(
                       Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                       "crewchief-linux",
                       "settings.json");
            Load();
        }

        public static UserSettings GetUserSettings() => instance ??= new UserSettings();

        public string SettingsFile => path;

        public void Set(string name, object value)
        {
            values[name] = Convert.ToString(value, CultureInfo.InvariantCulture);
            Save();
        }

        public int getInt(string name)
        {
            return getInt(name, 0);
        }

        public int getInt(string name, int defaultValue)
        {
            return values.TryGetValue(name, out var raw)
                   && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : defaultValue;
        }

        public float getFloat(string name, float defaultValue = 0f)
        {
            return values.TryGetValue(name, out var raw)
                   && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : defaultValue;
        }

        public string getString(string name, string defaultValue = null)
        {
            return values.TryGetValue(name, out var raw) ? raw : defaultValue;
        }

        // LINUX PORT: upstream's RF2 reader asks for this spelling.
        public bool getBoolean(string name) => getBool(name);

        public bool getBool(string name, bool defaultValue = false)
        {
            return values.TryGetValue(name, out var raw) && bool.TryParse(raw, out var parsed)
                ? parsed
                : defaultValue;
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
                if (loaded == null)
                {
                    return;
                }
                foreach (var entry in loaded)
                {
                    values[entry.Key] = entry.Value;
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"could not read {path}: {error.Message}");
            }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllText(path, JsonConvert.SerializeObject(values, Formatting.Indented));
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"could not write {path}: {error.Message}");
            }
        }
    }
}
