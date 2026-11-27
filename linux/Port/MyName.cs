using System;

namespace CrewChiefV4.Linux
{
    /// <summary>
    /// CrewChief asks once what to call the driver and uses that name in its messages
    /// (upstream's MyName dialog, FIRST_RUN flow). The port stores the same value under
    /// "my_name" and greets the driver with it.
    /// </summary>
    public static class MyName
    {
        public static string Name
        {
            get => UserSettings.GetUserSettings().getString("my_name");
            set
            {
                var trimmed = value?.Trim();
                UserSettings.GetUserSettings().Set("my_name", string.IsNullOrEmpty(trimmed) ? string.Empty : trimmed);
            }
        }

        public static bool IsSet => !string.IsNullOrWhiteSpace(Name);

        public static string Greeting() =>
            IsSet ? $"Hello, {Name}." : "Hello. Tell me your name from File → Set your name.";
    }
}
