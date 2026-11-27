using System;
using System.Linq;
using Avalonia;

namespace CrewChiefV4.Linux.Gui
{
    internal static class Program
    {
        public static bool SmokeTest { get; private set; }

        public static bool AutoStart { get; private set; }

        public static bool UseLmu { get; private set; }

        public static int Port { get; private set; } = 5606;

        public static double SmokeSeconds { get; private set; } = 2;

        public static string ScreenshotPath { get; private set; }

        [STAThread]
        public static int Main(string[] args)
        {
            SmokeTest = args.Contains("--smoke-test");
            AutoStart = args.Contains("--auto-start");
            UseLmu = args.Contains("--lmu");
            Port = IntArg(args, "--port", 5606);
            SmokeSeconds = IntArg(args, "--smoke-test-seconds", 2);

            var screenshotIndex = Array.IndexOf(args, "--screenshot");
            if (screenshotIndex >= 0 && screenshotIndex + 1 < args.Length)
            {
                ScreenshotPath = args[screenshotIndex + 1];
                return HeadlessRenderer.Run(ScreenshotPath);
            }

            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Avalonia 11 only had the X11 backend, so the window ran through XWayland. 12.1 ships
        // a native Wayland backend; use it when the compositor is usable and keep X11 as the
        // fallback (X11 sessions, remote desktops, no Wayland socket).
        public static AppBuilder BuildAvaloniaApp()
        {
            // The Wayland app_id defaults to the assembly name (CrewChiefV4.Linux.Gui), which
            // matches nothing in the menu; wheelgun.desktop and the installed launcher use
            // "wheelgun". Keep the three in step so the icon and taskbar grouping resolve.
            return AppBuilder.Configure<App>()
                .With(new WaylandPlatformOptions { AppId = "wheelgun" })
                .UsePlatformDetect()
                .UseWaylandWithFallback()
                .WithInterFont()
                .LogToTrace();
        }

        private static int IntArg(string[] args, string name, int fallback)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value)
                ? value
                : fallback;
        }
    }
}
