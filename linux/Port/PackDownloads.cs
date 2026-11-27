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
    public enum PackKind
    {
        SoundPack,
        DriverNames,
        Personalisations,
    }

    /// <summary>The state of one downloadable pack, as upstream's main window reports it.</summary>
    public sealed class PackState
    {
        public PackKind Kind;
        public string Label;
        public double Installed = -1;
        public double Latest = -1;
        public string DownloadUrl;
        public bool RequiresAnotherUpdate;
        public int VersionsBehind;

        /// <summary>True when the pack comes from the tree shipped with the port, not a download.</summary>
        public bool BundledOnly;

        public bool UpToDate => !BundledOnly && (Latest <= 0 || Installed >= Latest || DownloadUrl == null);

        public bool CanDownload => DownloadUrl != null && (BundledOnly || Installed < Latest);

        public string StatusText()
        {
            if (Installed < 0 && Latest < 0)
            {
                return $"No {Label} detected, unable to locate update";
            }
            if (BundledOnly)
            {
                return $"{Label} is bundled with the Linux port (v{Installed:0}), download to keep your own copy";
            }
            if (DownloadUrl == null || Installed >= Latest)
            {
                return $"{Label} is up to date" + (Installed >= 0 ? $" (v{Installed:0})" : "");
            }
            if (Installed < 0)
            {
                return $"No {Label} detected, press to download";
            }
            return VersionsBehind > 1
                ? $"Updated {Label} available, press to download ({VersionsBehind} updates)"
                : $"Updated {Label} available, press to download";
        }

        public override string ToString() => $"{Label}: {StatusText()}";
    }

    /// <summary>
    /// Port of upstream's SoundPacks.cs download machinery for the three packs CrewChief
    /// maintains: the language voice pack, driver names and personalisations. It keeps the
    /// same version files and the same "pick the newest update whose from-version is at or
    /// below the installed one" selection, so the same incremental zips are fetched.
    /// </summary>
    public static class PackDownloads
    {
        private static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

        public static string Label(PackKind kind) => kind switch
        {
            PackKind.SoundPack => "Sound Pack",
            PackKind.DriverNames => "Driver Names",
            PackKind.Personalisations => "Personalisations",
            _ => kind.ToString(),
        };

        private static string SectionName(PackKind kind) => kind switch
        {
            PackKind.SoundPack => "voice-messages",
            PackKind.DriverNames => "driver-names",
            PackKind.Personalisations => "personalisations",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>Upstream keeps each pack's version file in a different place.</summary>
        public static double ReadInstalledVersion(PackKind kind, string soundsDirectory)
        {
            var path = kind switch
            {
                PackKind.SoundPack => Path.Combine(soundsDirectory, "sound_pack_version_info.txt"),
                PackKind.DriverNames => Path.Combine(soundsDirectory, "driver_names", "driver_names_version_info.txt"),
                PackKind.Personalisations => Path.Combine(soundsDirectory, "personalisations", "personalisations_version_info.txt"),
                _ => null,
            };
            if (path == null || !File.Exists(path))
            {
                return -1;
            }
            foreach (var line in File.ReadLines(path))
            {
                if (double.TryParse(line.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var version))
                {
                    return version;
                }
            }
            return -1;
        }

        /// <summary>Installed version, preferring the user's pack over the bundled one.</summary>
        public static double InstalledVersion(PackKind kind)
        {
            var user = ReadInstalledVersion(kind, LanguagePacks.UserSoundsDirectory);
            return user >= 0 ? user : ReadInstalledVersion(kind, LanguagePacks.BundledSoundsDirectory);
        }

        /// <summary>
        /// Checks all three packs for the active language. Uses upstream's rule: walk the
        /// updates in ascending order and keep the last one whose from-version is not above
        /// the installed version.
        /// </summary>
        public static async Task<List<PackState>> CheckAsync(
            string language = null,
            CancellationToken cancellationToken = default)
        {
            language ??= LanguagePacks.ActiveLanguage;
            var document = XDocument.Parse(
                await LanguagePacks.FetchCatalogXmlAsync(cancellationToken).ConfigureAwait(false));

            var sounds = document.Descendants("sounds").FirstOrDefault(element =>
                string.Equals(element.Attribute("language")?.Value, language, StringComparison.OrdinalIgnoreCase));

            var states = new List<PackState>();
            foreach (var kind in new[] { PackKind.SoundPack, PackKind.DriverNames, PackKind.Personalisations })
            {
                var userInstalled = ReadInstalledVersion(kind, LanguagePacks.UserSoundsDirectory);
                var state = new PackState
                {
                    Kind = kind,
                    Label = Label(kind),
                    Installed = userInstalled >= 0
                        ? userInstalled
                        : ReadInstalledVersion(kind, LanguagePacks.BundledSoundsDirectory),
                    BundledOnly = userInstalled < 0,
                };

                var section = sounds?.Descendants(SectionName(kind)).FirstOrDefault();
                if (section != null)
                {
                    if (double.TryParse(section.Attribute("latest-version")?.Value,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var latest))
                    {
                        state.Latest = latest;
                    }

                    var packs = section.Descendants("update-pack")
                        .Select(element => new
                        {
                            Url = element.Attribute("url")?.Value,
                            From = int.TryParse(element.Attribute("updates-from-version")?.Value, out var from)
                                ? from
                                : int.MaxValue,
                        })
                        .Where(pack => !string.IsNullOrEmpty(pack.Url))
                        .OrderBy(pack => pack.From)
                        .ToList();

                    if (packs.Count > 0)
                    {
                        var selected = packs[0];
                        if (!state.BundledOnly)
                        {
                            foreach (var pack in packs)
                            {
                                if (state.Installed < pack.From)
                                {
                                    break;
                                }
                                selected = pack;
                            }
                        }
                        state.DownloadUrl = selected.Url;
                        state.VersionsBehind = (int)(state.Latest - Math.Max(0, state.Installed));
                        state.RequiresAnotherUpdate = state.VersionsBehind > 1;
                    }
                }

                // Upstream only exposes a URL when there is something newer to fetch, but a
                // pack that only exists in the bundled tree can still be copied into the
                // user's folder from the base pack.
                if (!state.BundledOnly && state.Latest > 0 && state.Installed >= state.Latest)
                {
                    state.DownloadUrl = null;
                }

                states.Add(state);
            }
            return states;
        }

        /// <summary>Downloads and installs one pack, reporting (message, fraction 0..1).</summary>
        public static async Task<PackState> DownloadAsync(
            PackState state,
            IProgress<(string Message, double Fraction)> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (state.DownloadUrl == null)
            {
                throw new InvalidOperationException($"No download available for {state.Label}");
            }

            Directory.CreateDirectory(LanguagePacks.DataDirectory);
            var zip = Path.Combine(LanguagePacks.DataDirectory, $"temp_{state.Kind}.zip");
            progress?.Report(($"Downloading {state.Label}…", 0));

            try
            {
                using (var response = await http.GetAsync(state.DownloadUrl,
                           HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var total = response.Content.Headers.ContentLength;
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var destination = File.Create(zip);
                    var buffer = new byte[81920];
                    long copied = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        copied += read;
                        if (total > 0)
                        {
                            progress?.Report(($"Downloading {state.Label}… {copied * 100 / total.Value}%",
                                (double)copied / total.Value));
                        }
                    }
                }

                progress?.Report(($"Installing {state.Label}…", 1));
                InstallZip(zip, state.Kind, state.Latest);
                progress?.Report(($"{state.Label} installed", 1));
            }
            finally
            {
                try { File.Delete(zip); } catch { /* best effort */ }
            }

            var checkedAgain = await CheckAsync(LanguagePacks.ActiveLanguage, cancellationToken).ConfigureAwait(false);
            return checkedAgain.First(s => s.Kind == state.Kind);
        }

        /// <summary>
        /// Merges a pack zip into the sounds folder. The zips carry their own top-level
        /// folders (voice/, driver_names/, personalisations/), so entries are laid over the
        /// existing tree, the way upstream's extract-then-copy step does.
        /// </summary>
        public static void InstallZip(string zipPath, PackKind kind, double version)
        {
            var sounds = LanguagePacks.UserSoundsDirectory;
            Directory.CreateDirectory(sounds);
            var staging = Path.Combine(LanguagePacks.DataDirectory, "unpack_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);

                foreach (var file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(staging, file);
                    var target = Path.Combine(sounds, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);
                }

                // Keep the version files authoritative even if a pack omitted them.
                var versionFile = kind switch
                {
                    PackKind.SoundPack => Path.Combine(sounds, "sound_pack_version_info.txt"),
                    PackKind.DriverNames => Path.Combine(sounds, "driver_names", "driver_names_version_info.txt"),
                    PackKind.Personalisations => Path.Combine(sounds, "personalisations", "personalisations_version_info.txt"),
                    _ => null,
                };
                if (versionFile != null && version > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(versionFile)!);
                    File.WriteAllText(versionFile, version.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + Environment.NewLine);
                }
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
            }
        }
    }
}
