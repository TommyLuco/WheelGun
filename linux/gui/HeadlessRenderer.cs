using System;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace CrewChiefV4.Linux.Gui
{
    /// <summary>
    /// Renders the window off-screen to a PNG. Used to check the UI on machines without
    /// a compositor, and by the port's verification steps.
    /// </summary>
    internal static class HeadlessRenderer
    {
        public static int Run(string path)
        {
            AppBuilder.Configure<App>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont()
                .UseSkia()
                .SetupWithoutStarting();

            var window = new MainWindow();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.LoadDemoState();
            Dispatcher.UIThread.RunJobs();

            var frame = window.CaptureRenderedFrame();
            if (frame == null)
            {
                Console.Error.WriteLine("could not render a frame");
                return 1;
            }

            frame.Save(path);
            Console.WriteLine($"saved {path} ({window.Bounds.Width:F0}x{window.Bounds.Height:F0})");
            return 0;
        }
    }
}
