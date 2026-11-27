using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace CrewChiefV4.Linux.Gui
{
    public partial class NamePromptWindow : Window
    {
        public NamePromptWindow()
        {
            InitializeComponent();

            var nameBox = this.FindControl<TextBox>("NameBox");
            this.FindControl<Button>("OkButton").Click += (_, __) => Accept();
            this.FindControl<Button>("SkipButton").Click += (_, __) => Close(null);

            Opened += (_, __) => nameBox.Focus();
            nameBox.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    Accept();
                }
                else if (args.Key == Key.Escape)
                {
                    Close(null);
                }
            };
        }

        public NamePromptWindow(string current) : this()
        {
            this.FindControl<TextBox>("NameBox").Text = current ?? string.Empty;
        }

        private void Accept()
        {
            var name = this.FindControl<TextBox>("NameBox").Text;
            Close(string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        }
    }
}
