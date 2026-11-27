using System;
using System.Collections.Generic;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// Speaks English numbers from the sound pack's numbers folder.
    ///
    /// Upstream's number readers (NumberReaderEn and friends) turn a value into a list of
    /// clip folders the audio player plays in order; the port needs the same thing before
    /// the engineer can say anything more useful than "off the pace". Only English is
    /// implemented: the pack's other languages carry different number recordings and a
    /// different number reader, which is not ported yet.
    /// </summary>
    public static class NumberReader
    {
        private const string FolderNumbers = "numbers/";

        /// <summary>Whole number 0 - 99999 as clips. Reads "one hundred and five" style.</summary>
        public static List<string> Integer(int value)
        {
            var clips = new List<string>();
            if (value < 0)
            {
                clips.Add(FolderNumbers + "minus");
                value = -value;
            }

            if (value < 100)
            {
                clips.Add(FolderNumbers + value);
                return clips;
            }

            if (value < 1000)
            {
                var hundreds = value / 100;
                var rest = value % 100;
                if (hundreds > 1)
                {
                    clips.Add(FolderNumbers + hundreds);
                }
                if (rest == 0)
                {
                    clips.Add(FolderNumbers + "hundred");
                }
                else
                {
                    clips.Add(FolderNumbers + "hundred_and");
                    clips.AddRange(Integer(rest));
                }
                return clips;
            }

            var thousands = value / 1000;
            var remainder = value % 1000;
            clips.AddRange(Integer(thousands));
            clips.Add(remainder == 0 ? FolderNumbers + "thousand" : FolderNumbers + "thousand_and");
            if (remainder > 0)
            {
                clips.AddRange(Integer(remainder));
            }
            return clips;
        }

        /// <summary>
        /// A number with one decimal place ("3.2", "0.9"). The pack has combined recordings
        /// for 0.1 - 99.9 (numbers/4point2); a zero tenth uses the separate "point zero".
        /// </summary>
        public static List<string> OneDecimal(double value)
        {
            var clips = new List<string>();
            if (value < 0)
            {
                clips.Add(FolderNumbers + "minus");
                value = -value;
            }

            var rounded = Math.Round(value, 1);
            var whole = (int)Math.Floor(rounded);
            var tenth = (int)Math.Round((rounded - whole) * 10);
            if (tenth == 10)
            {
                whole++;
                tenth = 0;
            }

            if (whole <= 99)
            {
                if (tenth == 0)
                {
                    clips.Add(FolderNumbers + whole);
                    clips.Add(FolderNumbers + "point0");
                }
                else
                {
                    clips.Add($"{FolderNumbers}{whole}point{tenth}");
                }
                return clips;
            }

            clips.AddRange(Integer(whole));
            clips.Add(tenth == 0 ? FolderNumbers + "point0" : FolderNumbers + "point" + tenth);
            return clips;
        }

        /// <summary>
        /// A gap or duration in seconds, one decimal place, with the "seconds" word:
        /// "1.2 seconds". Gaps of a minute or more are read as whole minutes.
        /// </summary>
        public static List<string> Seconds(double value)
        {
            if (value >= 60)
            {
                var clips = Integer(Math.Max(1, (int)Math.Round(value / 60.0)));
                clips.Add(FolderNumbers + "minutes");
                return clips;
            }

            var seconds = OneDecimal(Math.Max(0.1, value));
            seconds.Add("timings/seconds");
            return seconds;
        }

        /// <summary>
        /// A lap time: "1:41.2" is read as the pack's combined "one forty-one" plus
        /// "point two"; sub-minute times read as "41 point 2".
        /// </summary>
        public static List<string> LapTime(double seconds)
        {
            var clips = new List<string>();

            // Truncate to tenths: rounding 59.96 up would need a "point ten" recording.
            var totalTenths = (int)Math.Floor(seconds * 10);
            if (totalTenths < 0)
            {
                totalTenths = 0;
            }
            var minutes = totalTenths / 600;
            var secs = (totalTenths - minutes * 600) / 10;
            var tenth = totalTenths % 10;

            if (minutes == 0)
            {
                if (secs == 0 && tenth == 0)
                {
                    // 0point0 is not in the pack; "zero point zero" still reads fine.
                    clips.Add(FolderNumbers + "0");
                    clips.Add(FolderNumbers + "point0");
                }
                else if (tenth == 0)
                {
                    clips.Add(FolderNumbers + secs);
                    clips.Add("numbers/seconds");
                }
                else
                {
                    clips.Add($"{FolderNumbers}{secs}point{tenth}");
                }
                return clips;
            }

            if (minutes <= 2)
            {
                if (secs == 0)
                {
                    clips.AddRange(Integer(minutes));
                    clips.Add(FolderNumbers + "minute");
                }
                else
                {
                    clips.Add($"{FolderNumbers}{minutes}_{secs:00}");
                }
                clips.Add(tenth == 0 ? FolderNumbers + "point0" : FolderNumbers + "point" + tenth);
                return clips;
            }

            // Very long laps (a lap of the Nordschleife is over 8 minutes): whole minutes
            // and whole seconds are enough.
            clips.AddRange(Integer(minutes));
            clips.Add(FolderNumbers + "minutes");
            if (secs > 0 || tenth > 0)
            {
                clips.AddRange(Integer(secs));
                if (tenth > 0)
                {
                    clips.Add(FolderNumbers + "point" + tenth);
                }
            }
            return clips;
        }
    }
}
