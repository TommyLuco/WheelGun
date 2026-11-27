using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace CrewChiefV4.Linux.Gui
{
    public partial class App : Application
    {
        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var window = new MainWindow();
                desktop.MainWindow = window;

                window.Opened += async (_, __) =>
                {
                    var settings = Current?.PlatformSettings?.GetType().FullName ?? "unknown";
                    Console.WriteLine($"GUI opened: {window.Bounds.Width:F0}x{window.Bounds.Height:F0} " +
                                      $"platform={settings} " +
                                      $"(WAYLAND_DISPLAY={Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? "unset"})");
                    if (Program.SmokeTest)
                    {
                        if (Program.AutoStart)
                        {
                            window.BeginListening(Program.Port);
                        }
                        else
                        {
                            window.LoadDemoState();
                        }

                        DispatcherTimer.RunOnce(
                            () =>
                            {
                                Console.WriteLine($"smoke-test: window is up, session frames={window.SessionFrames}, rendered frames={window.FrameCount}");
                                desktop.Shutdown();
                            },
                            TimeSpan.FromSeconds(Program.SmokeSeconds));
                    }
                    else
                    {
                        // Upstream asks this on first run, before anything else starts.
                        if (!MyName.IsSet)
                        {
                            await window.PromptForNameAsync();
                        }

                        if (Program.AutoStart)
                        {
                            window.BeginListening(Program.Port);
                        }
                    }
                };
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}
