using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Audio output for the port.
    ///
    /// The Windows app plays sound pack clips through NAudio/WASAPI. On Linux the WAVs are
    /// the same; they are handed to PipeWire (pw-play) or PulseAudio (paplay), falling back
    /// to ffplay. Start/stop mirrors the Windows "Start/Stop application" button: it starts
    /// or stops Crew Chief's own audio, never the game.
    /// </summary>
    public static class AudioOutput
    {
        private static readonly object gate = new();
        // Spotter calls are time-critical: they jump the queue and cut off whatever is
        // playing, the way upstream's "immediate" messages do.
        private static readonly ConcurrentQueue<string> urgentQueue = new();
        private static BlockingCollection<string> queue;
        private static Thread worker;
        private static Process current;
        private static bool running;

        public static string Player { get; } = FindPlayer();

        private static double volume = 1.0;

        /// <summary>Crew Chief / spotter volume, upstream's messages_volume (0 - 1).</summary>
        public static double Volume
        {
            get => volume;
            set => volume = Math.Clamp(value, 0.0, 1.0);
        }

        /// <summary>Upstream's background_volume (0 - 1); used for background sounds.</summary>
        public static double BackgroundVolume { get; set; } = 0.3;

        public static bool Running
        {
            get
            {
                lock (gate)
                {
                    return running;
                }
            }
        }

        public static bool Available => Player != null;

        public static event Action<string> Log;

        public static void Start()
        {
            lock (gate)
            {
                if (running)
                {
                    return;
                }
                running = true;
                queue = new BlockingCollection<string>();
                while (urgentQueue.TryDequeue(out _)) { /* fresh session */ }
                worker = new Thread(Loop) { IsBackground = true, Name = "crewchief-audio" };
                worker.Start();
            }
            Log?.Invoke(Player == null
                ? "no audio player found (install pipewire-utils or pulseaudio-utils); voice disabled"
                : $"audio started via {Player}");
        }

        public static void Stop()
        {
            Thread stopped;
            lock (gate)
            {
                if (!running)
                {
                    return;
                }
                running = false;
                try { queue?.CompleteAdding(); } catch { /* already completed */ }
                while (urgentQueue.TryDequeue(out _)) { /* dropped on stop */ }
                KillCurrent();
                stopped = worker;
                worker = null;
            }
            stopped?.Join(1500);
            queue?.Dispose();
            queue = null;
            Log?.Invoke("audio stopped");
        }

        /// <summary>Queues a WAV for playback if Crew Chief is running.</summary>
        public static bool Play(string path)
        {
            if (!Available || !File.Exists(path))
            {
                return false;
            }
            lock (gate)
            {
                if (!running || queue == null)
                {
                    return false;
                }
                queue.Add(path);
                return true;
            }
        }

        /// <summary>Plays a sound pack clip folder ("voice/acknowledge/radio_check"), picking one variant.</summary>
        public static bool PlayClip(string soundsDirectory, string clip)
        {
            var file = FindClip(soundsDirectory, clip);
            return file != null && Play(file);
        }

        /// <summary>
        /// Plays already-resolved files immediately: they go to the front of the queue and
        /// the current clip is cut off. Used for the spotter, where a late "car left" is
        /// worse than an interrupted one.
        /// </summary>
        public static bool PlayUrgentFiles(IReadOnlyList<string> files)
        {
            if (!Available || files == null || files.Count == 0)
            {
                return false;
            }
            lock (gate)
            {
                if (!running)
                {
                    return false;
                }
                foreach (var file in files)
                {
                    urgentQueue.Enqueue(file);
                }
                KillCurrent();
                return true;
            }
        }

        /// <summary>Picks one WAV from a clip folder, or null when the pack has no such clip.</summary>
        public static string FindClip(string soundsDirectory, string clip)
        {
            var directory = Path.Combine(soundsDirectory, clip);
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var clips = Directory.GetFiles(directory, "*.wav");
            return clips.Length == 0 ? null : clips[Random.Shared.Next(clips.Length)];
        }

        /// <summary>Synchronous playback used by diagnostics.</summary>
        public static int PlayAndWait(string path)
        {
            if (!Available)
            {
                return -1;
            }
            var process = StartPlayer(path);
            if (process == null)
            {
                return -1;
            }
            process.WaitForExit();
            return process.ExitCode;
        }

        private static void Loop()
        {
            BlockingCollection<string> source;
            lock (gate)
            {
                source = queue;
            }
            if (source == null)
            {
                return;
            }

            try
            {
                while (Running)
                {
                    string file;
                    if (!urgentQueue.TryDequeue(out file))
                    {
                        // Wait on the normal queue, but wake up to check urgent messages.
                        if (!source.TryTake(out file, 200))
                        {
                            if (source.IsCompleted)
                            {
                                break;
                            }
                            continue;
                        }
                    }
                    if (!Running)
                    {
                        break;
                    }

                    var process = StartPlayer(file);
                    if (process == null)
                    {
                        continue;
                    }

                    lock (gate)
                    {
                        if (!running)
                        {
                            try { process.Kill(entireProcessTree: true); } catch { /* gone */ }
                            break;
                        }
                        current = process;
                    }

                    try
                    {
                        process.WaitForExit();
                    }
                    catch (Exception)
                    {
                        // killed while stopping
                    }
                    finally
                    {
                        lock (gate)
                        {
                            if (ReferenceEquals(current, process))
                            {
                                current = null;
                            }
                        }
                        process.Dispose();
                    }
                }
            }
            catch (Exception error)
            {
                Log?.Invoke($"audio error: {error.Message}");
            }
        }

        private static Process StartPlayer(string path)
        {
            try
            {
                var info = new ProcessStartInfo(Player) { UseShellExecute = false };
                switch (Player)
                {
                    case "pw-play":
                        info.ArgumentList.Add("--volume");
                        info.ArgumentList.Add(Volume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case "paplay":
                        info.ArgumentList.Add("--volume=" + (int)Math.Round(Volume * 65536));
                        break;
                    case "ffplay":
                        info.ArgumentList.Add("-nodisp");
                        info.ArgumentList.Add("-autoexit");
                        info.ArgumentList.Add("-loglevel");
                        info.ArgumentList.Add("quiet");
                        info.ArgumentList.Add("-volume");
                        info.ArgumentList.Add(((int)Math.Round(Volume * 100)).ToString());
                        break;
                }
                info.ArgumentList.Add(path);
                return Process.Start(info);
            }
            catch (Exception error)
            {
                Log?.Invoke($"could not start {Player}: {error.Message}");
                return null;
            }
        }

        private static void KillCurrent()
        {
            var process = current;
            current = null;
            if (process == null)
            {
                return;
            }
            try { process.Kill(entireProcessTree: true); } catch { /* already exited */ }
            process.Dispose();
        }

        private static string FindPlayer()
        {
            var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var candidate in new[] { "pw-play", "paplay", "ffplay" })
            {
                foreach (var directory in directories)
                {
                    try
                    {
                        if (File.Exists(Path.Combine(directory, candidate)))
                        {
                            return candidate;
                        }
                    }
                    catch (Exception)
                    {
                        // unreadable PATH entry
                    }
                }
            }
            return null;
        }
    }
}
