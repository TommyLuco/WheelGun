using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// A voice pack language that is either installed locally or offered by CrewChief's
    /// update catalogue.
    /// </summary>
    public sealed class LanguagePack
    {
        public string Code = "en";
        public string Name = "English";
        public string Version;
        public bool Installed;
        public string Directory;
        public string LatestVersion;
        public string DownloadUrl;

        public string Describe() => Installed
            ? $"{Name} ({Code}) — installed{(Version != null ? $", v{Version}" : "")}"
            : $"{Name} ({Code}) — available{(LatestVersion != null ? $", v{LatestVersion}" : "")}";

        public override string ToString() => Describe();
    }

    /// <summary>
    /// CrewChief's language packs are sound packs: each one ships a sound_pack_language.txt
    /// file (en, it, pt-br, ...) that downstream code uses to pick the voice set, number
    /// reader and language-specific phrases. Upstream downloads them from the update XML
    /// (the &lt;sounds language="..."&gt; sections) and installs them under
    /// AppData/Local/CrewChiefV4/sounds; here the same layout lives in the Linux data dir.
    /// </summary>
    public static class LanguagePacks
    {
        public const string CatalogUrl = "https://thecrewchief.org/downloads.php?do=downloadxml";

        private static readonly HttpClient http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10),
        };

        public static string DataDirectory
        {
            get
            {
                var settings = UserSettings.GetUserSettings().SettingsFile;
                var directory = Path.GetDirectoryName(settings);
                if (!string.IsNullOrEmpty(directory))
                {
                    return directory;
                }
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "crewchief-linux");
            }
        }

        /// <summary>Where downloaded and user-installed packs go.</summary>
        public static string UserSoundsDirectory => Path.Combine(DataDirectory, "sounds");

        /// <summary>Packs shipped next to the port, used until a language is installed.</summary>
        public static string BundledSoundsDirectory
        {
            get
            {
                var overridden = Environment.GetEnvironmentVariable("CREWCHIEF_SOUNDS_DIR");
                if (!string.IsNullOrEmpty(overridden))
                {
                    return overridden;
                }

                var local = Path.Combine(AppContext.BaseDirectory, "sounds");
                if (Directory.Exists(local))
                {
                    return local;
                }

                // In a source checkout the packs sit next to the cloned upstream tree.
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                for (var depth = 0; depth < 6 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, "upstream", "CrewChiefV4", "sounds");
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                return local;
            }
        }

        private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = "English",
            ["it"] = "Italian",
            ["de"] = "German",
            ["fr"] = "French",
            ["es"] = "Spanish",
            ["pt-br"] = "Portuguese (Brazil)",
            ["pt"] = "Portuguese",
            ["nl"] = "Dutch",
            ["pl"] = "Polish",
            ["ru"] = "Russian",
            ["ja"] = "Japanese",
            ["zh"] = "Chinese",
        };

        public static string DisplayName(string code) =>
            code != null && Names.TryGetValue(code, out var name) ? name : code ?? "English";

        /// <summary>
        /// Active voice language: explicit setting, else whatever the installed packs declare,
        /// else the bundled pack, else English.
        /// </summary>
        public static string ActiveLanguage
        {
            get
            {
                var configured = UserSettings.GetUserSettings().getString("sound_pack_language");
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    return configured;
                }
                var declared = ReadLanguage(UserSoundsDirectory) ?? ReadLanguage(BundledSoundsDirectory);
                return declared ?? "en";
            }
            set
            {
                UserSettings.GetUserSettings().Set("sound_pack_language", value);
            }
        }

        /// <summary>Sounds folder to play from: the installed pack, else the bundled one.</summary>
        public static string ActiveSoundsDirectory
        {
            get
            {
                if (Directory.Exists(Path.Combine(UserSoundsDirectory, "voice")))
                {
                    return UserSoundsDirectory;
                }
                return BundledSoundsDirectory;
            }
        }

        public static string ReadLanguage(string soundsDirectory)
        {
            try
            {
                var file = Path.Combine(soundsDirectory, "sound_pack_language.txt");
                if (!File.Exists(file))
                {
                    return null;
                }
                var line = File.ReadLines(file).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                return line?.Trim();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string ReadVersion(string soundsDirectory)
        {
            try
            {
                var file = Path.Combine(soundsDirectory, "sound_pack_version_info.txt");
                if (!File.Exists(file))
                {
                    return null;
                }
                return File.ReadLines(file).FirstOrDefault()?.Trim();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Installed languages, user packs taking precedence over bundled ones.</summary>
        public static List<LanguagePack> Installed()
        {
            var packs = new Dictionary<string, LanguagePack>(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in new[] { UserSoundsDirectory, BundledSoundsDirectory })
            {
                var code = ReadLanguage(directory);
                if (code == null || packs.ContainsKey(code))
                {
                    continue;
                }
                packs[code] = new LanguagePack
                {
                    Code = code,
                    Name = DisplayName(code),
                    Version = ReadVersion(directory),
                    Installed = true,
                    Directory = directory,
                };
            }
            return packs.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Reads the update catalogue and returns every language CrewChief publishes packs
        /// for, with the version offered. Cached next to the settings for offline use.
        /// </summary>
        public static async Task<List<LanguagePack>> FetchCatalogAsync(CancellationToken cancellationToken = default)
        {
            var document = XDocument.Parse(await FetchCatalogXmlAsync(cancellationToken).ConfigureAwait(false));
            var catalog = new List<LanguagePack>();
            foreach (var sounds in document.Descendants("sounds"))
            {
                var code = sounds.Attribute("language")?.Value;
                if (string.IsNullOrWhiteSpace(code))
                {
                    continue;
                }
                var voiceMessages = sounds.Descendants("voice-messages").FirstOrDefault();
                var latest = voiceMessages?.Attribute("latest-version")?.Value;
                var basePack = voiceMessages?.Descendants("update-pack")
                    .Select(element => new
                    {
                        Url = element.Attribute("url")?.Value,
                        From = int.TryParse(element.Attribute("updates-from-version")?.Value, out var from) ? from : int.MaxValue,
                    })
                    .Where(pack => !string.IsNullOrEmpty(pack.Url))
                    .OrderBy(pack => pack.From)
                    .FirstOrDefault();
                catalog.Add(new LanguagePack
                {
                    Code = code,
                    Name = DisplayName(code),
                    LatestVersion = latest,
                    DownloadUrl = basePack?.Url,
                });
            }
            return catalog;
        }

        public static string CatalogPath => Path.Combine(DataDirectory, "update_catalog.xml");

        /// <summary>The update XML, cached on disc so pack checks work offline.</summary>
        public static async Task<string> FetchCatalogXmlAsync(CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            try
            {
                var xml = await http.GetStringAsync(CatalogUrl, cancellationToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(CatalogPath, xml, cancellationToken).ConfigureAwait(false);
                return xml;
            }
            catch (Exception)
            {
                if (!File.Exists(CatalogPath))
                {
                    throw;
                }
                return await File.ReadAllTextAsync(CatalogPath, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Installed packs plus catalogue languages that are not installed, so a frontend can
        /// show "install" and "update" in one list.
        /// </summary>
        public static async Task<List<LanguagePack>> AvailableAsync(CancellationToken cancellationToken = default)
        {
            var available = Installed();
            try
            {
                foreach (var entry in await FetchCatalogAsync(cancellationToken).ConfigureAwait(false))
                {
                    var existing = available.FirstOrDefault(p =>
                        string.Equals(p.Code, entry.Code, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        available.Add(entry);
                    }
                    else
                    {
                        existing.LatestVersion = entry.LatestVersion;
                        existing.DownloadUrl = entry.DownloadUrl;
                    }
                }
            }
            catch (Exception)
            {
                // Offline: installed packs are still usable.
            }
            return available.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Download URL for a language's full (base) voice pack.</summary>
        public static async Task<string> BasePackUrlAsync(string code, CancellationToken cancellationToken = default)
        {
            var xml = await http.GetStringAsync(CatalogUrl, cancellationToken).ConfigureAwait(false);
            var document = XDocument.Parse(xml);
            var sounds = document.Descendants("sounds").FirstOrDefault(s =>
                string.Equals(s.Attribute("language")?.Value, code, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"CrewChief publishes no voice pack for '{code}'");

            var packs = sounds.Descendants("update-pack")
                .Select(element => new
                {
                    Url = element.Attribute("url")?.Value,
                    From = int.TryParse(element.Attribute("updates-from-version")?.Value, out var from) ? from : int.MaxValue,
                })
                .Where(pack => !string.IsNullOrEmpty(pack.Url))
                .OrderBy(pack => pack.From)
                .ToList();

            if (packs.Count == 0)
            {
                throw new InvalidOperationException($"No download for voice pack '{code}'");
            }
            return packs[0].Url;
        }

        /// <summary>Downloads and installs a language's voice pack (the big one).</summary>
        public static async Task<LanguagePack> DownloadAsync(
            string code,
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            progress?.Report($"Looking up the {DisplayName(code)} voice pack…");
            var url = await BasePackUrlAsync(code, cancellationToken).ConfigureAwait(false);

            Directory.CreateDirectory(DataDirectory);
            var zip = Path.Combine(DataDirectory, $"temp_{code}_sound_pack.zip");
            progress?.Report($"Downloading {DisplayName(code)} voice pack (this can be large)…");

            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var destination = File.Create(zip);
                var buffer = new byte[81920];
                long copied = 0;
                int read;
                var lastReported = -1;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    copied += read;
                    if (total > 0)
                    {
                        var percent = (int)(copied * 100 / total.Value);
                        if (percent != lastReported && percent % 5 == 0)
                        {
                            lastReported = percent;
                            progress?.Report($"Downloading {DisplayName(code)} voice pack: {percent}%");
                        }
                    }
                }
            }

            progress?.Report("Installing voice pack…");
            try
            {
                return InstallZip(zip, code, progress);
            }
            finally
            {
                try { File.Delete(zip); } catch { /* best effort */ }
            }
        }

        /// <summary>
        /// Installs a voice pack zip. Community language packs are just zips of the sounds
        /// folder, either with the folder or with its contents at the root.
        /// </summary>
        public static LanguagePack InstallZip(string zipPath, string code = null, IProgress<string> progress = null)
        {
            Directory.CreateDirectory(UserSoundsDirectory);
            var staging = Path.Combine(DataDirectory, "unpack_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);

                var root = ResolvePackRoot(staging);
                var declared = ReadLanguage(root) ?? ReadLanguage(staging);

                if (code == null)
                {
                    code = declared;
                }
                if (code == null)
                {
                    throw new InvalidOperationException(
                        $"'{Path.GetFileName(zipPath)}' has no sound_pack_language.txt, so its language is unknown");
                }

                var files = 0;
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(root, file);
                    var target = Path.Combine(UserSoundsDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);
                    files++;
                }

                File.WriteAllText(Path.Combine(UserSoundsDirectory, "sound_pack_language.txt"), code + Environment.NewLine);
                ActiveLanguage = code;
                progress?.Report($"Installed {DisplayName(code)} ({code}), {files} files");

                return new LanguagePack
                {
                    Code = code,
                    Name = DisplayName(code),
                    Version = ReadVersion(UserSoundsDirectory),
                    Installed = true,
                    Directory = UserSoundsDirectory,
                };
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
            }
        }

        /// <summary>Finds the directory that actually contains the sounds tree.</summary>
        private static string ResolvePackRoot(string staging)
        {
            var soundsFolder = Path.Combine(staging, "sounds");
            if (Directory.Exists(soundsFolder))
            {
                return soundsFolder;
            }
            // Some packs wrap everything in a single named folder.
            var directories = Directory.GetDirectories(staging);
            if (directories.Length == 1
                && !Directory.EnumerateFiles(staging).Any()
                && Directory.Exists(Path.Combine(directories[0], "sounds")))
            {
                return Path.Combine(directories[0], "sounds");
            }
            return staging;
        }
    }
}
