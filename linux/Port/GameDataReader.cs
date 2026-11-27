using System;
using System.IO;
using Newtonsoft.Json;

namespace CrewChiefV4
{
    /// <summary>
    /// Linux replacement for upstream's AllGames/GameDataReader.cs.
    ///
    /// Upstream's version is welded to the WinForms console window, the DataFiles
    /// Windows folder layout and CrewChief's trace machinery. Everything the concrete
    /// readers actually use is reproduced here 1:1, so PCars2UDPreader and
    /// PCars2SharedMemoryReader compile and run unmodified. Dump/replay files are
    /// written as JSON instead of BinaryFormatter blobs.
    /// </summary>
    public abstract class GameDataReader
    {
        public bool dumpToFile = false;
        public bool currentlyTracingGameData = false;

        protected string filenameToDump;
        protected string dataFilesPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "crewchief-linux",
            "logs");

        public static string dumpedFilePath { get; private set; }

        protected abstract bool InitialiseInternal();

        public abstract object ReadGameData(bool forSpotter);

        public abstract void Dispose();

        public abstract void DumpRawGameData();

        public virtual bool hasNewSpotterData() => false;

        public virtual void stop()
        {
            Dispose();
        }

        public abstract TracedGameData ReadGameDataFromFile(string filename, int pauseBeforeStart);

        public abstract void ResetGameDataFromFile();

        public virtual void DisconnectFromProcess() => Dispose();

        public class TracedGameData
        {
            public object GameData;
            public long TicksWhenRead;
        }

        protected string SerializeObject<T>(T data, string filename)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filename) ?? dataFilesPath);
            File.WriteAllText(filename, JsonConvert.SerializeObject(data, Formatting.Indented));
            dumpedFilePath = filename;
            return filename;
        }

        protected T DeSerializeObject<T>(string filename)
        {
            if (!File.Exists(filename))
            {
                return default;
            }
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(filename));
        }
    }
}
