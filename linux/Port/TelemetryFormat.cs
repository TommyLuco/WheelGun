using System;

namespace CrewChiefV4.Linux
{
    /// <summary>Display helpers shared by the window, the console and the dump command.</summary>
    public static class TelemetryFormat
    {
        public static string Lap(double seconds) =>
            seconds <= 0
                ? "—"
                : seconds >= 60
                    ? $"{(int)(seconds / 60)}:{(seconds - 60 * Math.Floor(seconds / 60)):00.0}"
                    : $"{seconds:0.0}";

        /// <summary>Gap to a car: "1.2s", "1:05", or "—" when the game has not reported one.</summary>
        public static string Gap(double seconds)
        {
            if (seconds < 0)
            {
                return "—";
            }
            return seconds >= 60
                ? $"{(int)(seconds / 60)}:{(seconds - 60 * Math.Floor(seconds / 60)):00}"
                : $"{seconds:0.0}s";
        }

        /// <summary>Front and rear average tyre temperature, e.g. "88 / 79 °C".</summary>
        public static string Tyres(float[] celsius)
        {
            if (celsius == null || celsius.Length < 4)
            {
                return "—";
            }
            var front = (celsius[0] + celsius[1]) / 2f;
            var rear = (celsius[2] + celsius[3]) / 2f;
            return $"{front:0} / {rear:0} °C";
        }

        /// <summary>Percent worn per wheel, e.g. "12/14/18/17 %".</summary>
        public static string Wear(float[] percent) =>
            percent == null || percent.Length < 4
                ? "—"
                : $"{percent[0]:0}/{percent[1]:0}/{percent[2]:0}/{percent[3]:0} %";

        public static double AverageFront(float[] celsius) =>
            celsius == null || celsius.Length < 4 ? 0 : (celsius[0] + celsius[1]) / 2.0;

        public static double AverageRear(float[] celsius) =>
            celsius == null || celsius.Length < 4 ? 0 : (celsius[2] + celsius[3]) / 2.0;

        /// <summary>Minutes left in a timed session, or null when the game does not say.</summary>
        public static string SessionTime(double seconds)
        {
            if (seconds <= 0)
            {
                return "—";
            }
            if (seconds < 60)
            {
                return "<1 min";
            }
            return $"{(int)Math.Ceiling(seconds / 60)} min";
        }
    }
}
