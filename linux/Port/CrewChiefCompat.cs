using System;

namespace CrewChiefV4
{
    /// <summary>
    /// The parts of CrewChiefV4.CrewChief the readers touch. Upstream's CrewChief.cs is
    /// the app's main loop (1590 lines, WinForms and audio bound); the Linux port brings
    /// those pieces across stage by stage, and this stand-in shrinks as it does.
    /// </summary>
    public static class CrewChief
    {
        public static GameDefinition gameDefinition = new GameDefinition();

        public static Debugging Debug = new Debugging();
    }

    public class GameDefinition
    {
        public string friendlyName = "Project CARS 2";

        public string commandLineName = "pcars2";
    }

    public class Debugging
    {
        /// <summary>Usage: catch (Exception e) when (CrewChief.Debug.LogException(e))</summary>
        public bool LogException(Exception exception)
        {
            Log.Exception(exception, "unhandled");
            return true;
        }
    }
}
