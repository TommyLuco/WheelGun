using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CrewChiefV4.Linux.Gui
{
    /// <summary>
    /// One-button offer shown when LMU is running but exports no telemetry buffers.
    /// Closing the window any other way counts as "not now".
    /// </summary>
    public partial class LmuSetupWindow : Window
    {
        public LmuSetupWindow()
        {
            InitializeComponent();
        }

        private void OnAccept(object sender, RoutedEventArgs e) => Close(true);

        private void OnCancel(object sender, RoutedEventArgs e) => Close(false);
    }
}
