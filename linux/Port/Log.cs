using System;

namespace CrewChiefV4
{
    /// <summary>
    /// Linux replacement for upstream's Logging.cs. Upstream's logger writes to the
    /// WinForms console window and talks to toast notifications and the settings
    /// file, so the same call surface is provided over stdout/stderr instead.
    /// </summary>
    public static class Log
    {
        public static bool VerboseEnabled = false;

        public static void Exception(Exception exception, string optionalText = "")
        {
            Console.Error.WriteLine(string.IsNullOrEmpty(optionalText)
                ? $"Exception: {exception}"
                : $"{optionalText}: {exception}");
        }

        public static void Error(string message) => Console.Error.WriteLine($"Error: {message}");

        public static void Error(string message, object arg1) => Error(string.Format(message, arg1));

        public static void Warning(string message) => Console.Error.WriteLine($"Warning: {message}");

        public static void Info(string message) => Console.WriteLine(message);

        public static void Debug(string message)
        {
            if (VerboseEnabled)
            {
                Console.WriteLine($"Debug: {message}");
            }
        }

        public static void DebugError(string message) => Console.Error.WriteLine($"Debug error: {message}");

        public static void Verbose(string message)
        {
            if (VerboseEnabled)
            {
                Console.WriteLine($"Verbose: {message}");
            }
        }

        public static void Commentary(string message)
        {
            if (VerboseEnabled)
            {
                Console.WriteLine($"Commentary: {message}");
            }
        }

        public static FluentMessage DontSpam(string message) => new FluentMessage(message);

        public class FluentMessage
        {
            private readonly string message;

            public FluentMessage(string message) => this.message = message;

            public void Commentary() => Log.Commentary(message);

            public void Verbose() => Log.Verbose(message);

            public void Debug() => Log.Debug(message);

            public void Warning() => Log.Warning(message);

            public void Error() => Log.Error(message);

            public void Info() => Log.Info(message);

            public void Exception(Exception exception) => Log.Exception(exception, message);
        }
    }
}
