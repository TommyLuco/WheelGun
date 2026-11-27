using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;

namespace rF2SharedMemory
{
    /// <summary>
    /// Opens the rF2/LMU shared memory buffers on Linux.
    ///
    /// Under Windows the game and the plugin create named mappings, which
    /// MemoryMappedFile.OpenExisting can attach to. Proton keeps those mappings inside the
    /// Wine prefix, so on Linux the buffers have to be exported to /dev/shm: the
    /// Wine-specific rF2SharedMemoryMapPlugin build and the community bridges
    /// (winecarte, simshmbridge, Datalink) all publish them there under the same names.
    /// </summary>
    public static class SharedMemoryFiles
    {
        public static string Directory
        {
            get
            {
                var overridden = Environment.GetEnvironmentVariable("CREWCHIEF_SHM_DIR");
                return string.IsNullOrEmpty(overridden) ? "/dev/shm" : overridden;
            }
        }

        public static bool Exists(string name) => Resolve(name) != null;

        public static string PathFor(string name) => Path.Combine(Directory, name);

        /// <summary>
        /// The same buffer can be exported under several names: the LMU 3.8 plugin uses
        /// $LMU.3.8.SMMP_*, rFactor 2's plugin uses $rF2.3.8.SMMP_* or the older
        /// $rFactor2SMMP_* names, and a few bridges strip the dollar signs because they are
        /// awkward in shell scripts. All layouts are byte-identical, so any of them works.
        /// </summary>
        public static IEnumerable<string> Candidates(string name)
        {
            yield return name;

            var suffix = Suffix(name);
            if (suffix != null)
            {
                yield return "$rF2.3.8.SMMP_" + suffix;
                yield return "$LMU.3.8.SMMP_" + suffix;
                yield return "$rFactor2SMMP_" + suffix;
            }

            yield return name.Replace("$", string.Empty);
            if (suffix != null)
            {
                yield return "rFactor2SMMP_" + suffix;
            }
        }

        private static string Suffix(string name)
        {
            var index = name.IndexOf("SMMP_", StringComparison.Ordinal);
            return index >= 0 ? name.Substring(index + "SMMP_".Length) : null;
        }

        /// <summary>Full path of the first exported name that exists, or null.</summary>
        public static string Resolve(string name)
        {
            foreach (var candidate in Candidates(name))
            {
                var path = PathFor(candidate);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

        /// <summary>Every buffer exported for these names, for diagnostics.</summary>
        public static List<string> ExportedNames(IEnumerable<string> names) =>
            names.Select(Resolve).Where(path => path != null).Distinct().ToList();

        public static MemoryMappedFile Open(string name)
        {
            var path = Resolve(name);
            if (path == null)
            {
                var tried = string.Join(", ", Candidates(name).Select(PathFor));
                throw new FileNotFoundException(
                    $"shared memory buffer '{name}' not found. Tried: {tried}. " +
                    "Under Proton the Wine plugin or a bridge must export the buffers to /dev/shm " +
                    "(a Windows plugin's named mappings live inside the prefix as random u0-Shm_* files).",
                    PathFor(name));
            }

            return MemoryMappedFile.CreateFromFile(
                path,
                FileMode.Open,
                mapName: null,
                capacity: 0,
                access: MemoryMappedFileAccess.Read);
        }
    }
}
