using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CrewChiefV4.Linux;

namespace CrewChiefV4.Linux.Gui
{
    public partial class MainWindow : Window
    {
        private sealed class PackRow
        {
            public PackKind Kind;
            public TextBlock Status;
            public Button Button;
            public ProgressBar Progress;
            public PackState State;
        }

        private ITelemetrySource session;

        private TextBlock speedText;
        private TextBlock gearText;
        private TextBlock rpmText;
        private TextBlock fuelText;
        private TextBlock positionText;
        private TextBlock lapText;
        private TextBlock sessionText;
        private TextBlock gapText;
        private TextBlock bestLapText;
        private TextBlock tyresText;
        private TextBlock sessionTimeText;
        private Button askGapButton;
        private Button askFuelButton;
        private Button askTyresButton;
        private Button askTimeButton;
        private TextBlock statusText;
        private TextBlock footerText;
        private TextBlock versionText;
        private TextBlock subtitleText;
        private TextBox logBox;
        private ComboBox gameCombo;
        private NumericUpDown portBox;
        private Button startButton;
        private Button stopButton;
        private ComboBox languageCombo;
        private Button downloadLanguageButton;
        private Button installLanguageButton;
        private TextBlock languageStatusText;
        private MenuItem startMenuItem;
        private MenuItem stopMenuItem;
        private MenuItem exitMenuItem;
        private MenuItem checkUpdatesMenuItem;
        private MenuItem openSoundsMenuItem;
        private MenuItem clearLogMenuItem;
        private MenuItem aboutMenuItem;
        private MenuItem setNameMenuItem;
        private MenuItem testAudioMenuItem;
        private MenuItem installLmuPluginMenuItem;
        private bool lmuSetupOffered;
        private RaceEngineer engineer;
        private Slider messagesVolumeSlider;
        private Slider backgroundVolumeSlider;
        private TextBlock messagesVolumeLabel;
        private TextBlock backgroundVolumeLabel;

        private readonly List<PackRow> packRows = new();
        private bool packsBusy;
        private bool languageBusy;

        private DateTime lastRender = DateTime.MinValue;

        private long frames;

        public long FrameCount => frames;

        public long SessionFrames => session?.FrameCount ?? 0;

        public MainWindow()
        {
            InitializeComponent();

            speedText = this.FindControl<TextBlock>("SpeedText");
            gearText = this.FindControl<TextBlock>("GearText");
            rpmText = this.FindControl<TextBlock>("RpmText");
            fuelText = this.FindControl<TextBlock>("FuelText");
            positionText = this.FindControl<TextBlock>("PositionText");
            lapText = this.FindControl<TextBlock>("LapText");
            sessionText = this.FindControl<TextBlock>("SessionText");
            gapText = this.FindControl<TextBlock>("GapText");
            bestLapText = this.FindControl<TextBlock>("BestLapText");
            tyresText = this.FindControl<TextBlock>("TyresText");
            sessionTimeText = this.FindControl<TextBlock>("SessionTimeText");
            askGapButton = this.FindControl<Button>("AskGapButton");
            askFuelButton = this.FindControl<Button>("AskFuelButton");
            askTyresButton = this.FindControl<Button>("AskTyresButton");
            askTimeButton = this.FindControl<Button>("AskTimeButton");
            statusText = this.FindControl<TextBlock>("StatusText");
            footerText = this.FindControl<TextBlock>("FooterText");
            versionText = this.FindControl<TextBlock>("VersionText");
            subtitleText = this.FindControl<TextBlock>("SubtitleText");
            logBox = this.FindControl<TextBox>("LogBox");
            gameCombo = this.FindControl<ComboBox>("GameCombo");
            portBox = this.FindControl<NumericUpDown>("PortBox");
            startButton = this.FindControl<Button>("StartButton");
            stopButton = this.FindControl<Button>("StopButton");
            languageCombo = this.FindControl<ComboBox>("LanguageCombo");
            downloadLanguageButton = this.FindControl<Button>("DownloadLanguageButton");
            installLanguageButton = this.FindControl<Button>("InstallLanguageButton");
            languageStatusText = this.FindControl<TextBlock>("LanguageStatusText");

            startMenuItem = this.FindControl<MenuItem>("StartMenuItem");
            stopMenuItem = this.FindControl<MenuItem>("StopMenuItem");
            exitMenuItem = this.FindControl<MenuItem>("ExitMenuItem");
            checkUpdatesMenuItem = this.FindControl<MenuItem>("CheckUpdatesMenuItem");
            openSoundsMenuItem = this.FindControl<MenuItem>("OpenSoundsMenuItem");
            clearLogMenuItem = this.FindControl<MenuItem>("ClearLogMenuItem");
            aboutMenuItem = this.FindControl<MenuItem>("AboutMenuItem");
            setNameMenuItem = this.FindControl<MenuItem>("SetNameMenuItem");
            testAudioMenuItem = this.FindControl<MenuItem>("TestAudioMenuItem");
            installLmuPluginMenuItem = this.FindControl<MenuItem>("InstallLmuPluginMenuItem");
            messagesVolumeSlider = this.FindControl<Slider>("MessagesVolumeSlider");
            backgroundVolumeSlider = this.FindControl<Slider>("BackgroundVolumeSlider");
            messagesVolumeLabel = this.FindControl<TextBlock>("MessagesVolumeLabel");
            backgroundVolumeLabel = this.FindControl<TextBlock>("BackgroundVolumeLabel");

            SetupPackRows();

            // Only LMU while the Proton path is the focus; the CSV still carries the rest.
            var games = Games.All().Where(game => game.Code == "lmu").ToList();
            if (games.Count == 0)
            {
                games = Games.All();
            }
            gameCombo.ItemsSource = games;
            Console.WriteLine($"games: {games.Count} entries, {games.Count(g => g.Supported)} supported; name '{MyName.Name ?? "unset"}'");
            var savedGame = games.FirstOrDefault(game =>
                string.Equals(game.Code, UserSettings.GetUserSettings().getString("game_code"), StringComparison.OrdinalIgnoreCase));
            gameCombo.SelectedItem = games.FirstOrDefault(game => game.Code == "lmu")
                                     ?? savedGame
                                     ?? games.FirstOrDefault();
            gameCombo.SelectionChanged += (_, __) =>
            {
                if (gameCombo.SelectedItem is GameEntry game)
                {
                    UserSettings.GetUserSettings().Set("game_code", game.Code);
                }
            };

            messagesVolumeSlider.Value = Math.Clamp(
                UserSettings.GetUserSettings().getFloat("messages_volume", 1f), 0f, 1f);
            backgroundVolumeSlider.Value = Math.Clamp(
                UserSettings.GetUserSettings().getFloat("background_volume", 0.3f), 0f, 1f);
            ApplyVolumeSettings();
            messagesVolumeSlider.PropertyChanged += (_, args) =>
            {
                if (args.Property.Name == "Value")
                {
                    ApplyVolumeSettings();
                }
            };
            backgroundVolumeSlider.PropertyChanged += (_, args) =>
            {
                if (args.Property.Name == "Value")
                {
                    ApplyVolumeSettings();
                }
            };

            var configuredPort = UserSettings.GetUserSettings().getInt("udp_data_port", 5606);
            portBox.Value = configuredPort > 0 ? configuredPort : 5606;

            startButton.Click += OnStartClicked;
            stopButton.Click += OnStopClicked;
            languageCombo.SelectionChanged += (_, __) => OnLanguageSelected();
            downloadLanguageButton.Click += OnDownloadLanguageClicked;
            installLanguageButton.Click += OnInstallLanguageClicked;

            startMenuItem.Click += OnStartClicked;
            stopMenuItem.Click += OnStopClicked;
            exitMenuItem.Click += (_, __) => Close();
            checkUpdatesMenuItem.Click += (_, __) => _ = RefreshPacksAsync(announce: true);
            openSoundsMenuItem.Click += (_, __) => OpenSoundsFolder();
            clearLogMenuItem.Click += (_, __) => logBox.Text = string.Empty;
            aboutMenuItem.Click += (_, __) => ShowAbout();
            setNameMenuItem.Click += (_, __) => _ = PromptForNameAsync();
            testAudioMenuItem.Click += (_, __) => TestAudio();
            this.FindControl<Button>("TestVoiceButton").Click += (_, __) => TestAudio();
            askGapButton.Click += (_, __) => AskEngineer(EngineerReport.Gap);
            askFuelButton.Click += (_, __) => AskEngineer(EngineerReport.Fuel);
            askTyresButton.Click += (_, __) => AskEngineer(EngineerReport.Tyres);
            askTimeButton.Click += (_, __) => AskEngineer(EngineerReport.SessionTime);
            installLmuPluginMenuItem.Click += OnInstallLmuPlugin;
            AudioOutput.Log += OnSessionLog;

            stopMenuItem.IsEnabled = false;
            Closed += (_, __) =>
            {
                session?.Dispose();
                AudioOutput.Stop();
            };

            versionText.Text = $"Linux port {typeof(MainWindow).Assembly.GetName().Version}";
            UpdateGreeting();
            Append($"Wheelgun {typeof(MainWindow).Assembly.GetName().Version} — Linux port");
            Append(MyName.Greeting());
            Append("Select a game and press Start.");

            _ = LoadLanguagesAsync();
            _ = CheckAppVersionAsync();
        }

        private void SetupPackRows()
        {
            packRows.Add(new PackRow
            {
                Kind = PackKind.SoundPack,
                Status = this.FindControl<TextBlock>("SoundPackStatus"),
                Button = this.FindControl<Button>("SoundPackButton"),
                Progress = this.FindControl<ProgressBar>("SoundPackProgress"),
            });
            packRows.Add(new PackRow
            {
                Kind = PackKind.DriverNames,
                Status = this.FindControl<TextBlock>("DriverNamesStatus"),
                Button = this.FindControl<Button>("DriverNamesButton"),
                Progress = this.FindControl<ProgressBar>("DriverNamesProgress"),
            });
            packRows.Add(new PackRow
            {
                Kind = PackKind.Personalisations,
                Status = this.FindControl<TextBlock>("PersonalisationsStatus"),
                Button = this.FindControl<Button>("PersonalisationsButton"),
                Progress = this.FindControl<ProgressBar>("PersonalisationsProgress"),
            });

            foreach (var row in packRows)
            {
                row.Button.IsEnabled = false;
                row.Progress.Value = 0;
                row.Button.Click += (_, __) => _ = DownloadPackAsync(row);
            }
        }

        /// <summary>Checks the three packs the Windows app tracks, in the active language.</summary>
        public async Task RefreshPacksAsync(bool announce = false)
        {
            if (packsBusy)
            {
                return;
            }

            List<PackState> states;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                states = await PackDownloads.CheckAsync(LanguagePacks.ActiveLanguage, timeout.Token);
            }
            catch (Exception error)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var row in packRows)
                    {
                        row.Status.Text = "Update check failed";
                    }
                });
                Append($"could not check the update catalogue: {error.Message}");
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var row in packRows)
                {
                    var state = states.FirstOrDefault(s => s.Kind == row.Kind);
                    if (state == null)
                    {
                        continue;
                    }
                    row.State = state;
                    row.Status.Text = state.StatusText();
                    row.Button.Content = state.BundledOnly
                        ? "Download to my settings"
                        : state.Installed < 0
                            ? $"Download {state.Label.ToLowerInvariant()}"
                            : "Download update";
                    row.Button.IsEnabled = state.CanDownload && !packsBusy;
                }

                Console.WriteLine("packs: " + string.Join(" · ", states.Select(s => s.ToString())));
                if (announce)
                {
                    foreach (var state in states)
                    {
                        Append(state.ToString());
                    }
                }
            });
        }

        private async Task DownloadPackAsync(PackRow row)
        {
            if (packsBusy || row.State == null)
            {
                return;
            }

            packsBusy = true;
            foreach (var packRow in packRows)
            {
                packRow.Button.IsEnabled = false;
            }

            row.Progress.Value = 0;
            var progress = new Progress<(string Message, double Fraction)>(report =>
            {
                row.Status.Text = report.Message;
                row.Progress.Value = report.Fraction;
            });

            try
            {
                Append($"Downloading {row.State.Label}…");
                var updated = await PackDownloads.DownloadAsync(row.State, progress);
                row.Progress.Value = updated.Installed >= updated.Latest ? 1 : 0;
                Append($"{updated.Label}: {updated.StatusText()}");
            }
            catch (Exception error)
            {
                Append($"{row.State.Label} download failed: {error.Message}");
            }
            finally
            {
                packsBusy = false;
                await RefreshPacksAsync();
            }
        }

        private async Task CheckAppVersionAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var xml = await LanguagePacks.FetchCatalogXmlAsync(timeout.Token);
                var document = XDocument.Parse(xml);
                var latest = document.Descendants("version").FirstOrDefault()?.Value;
                if (latest != null)
                {
                    versionText.Text = $"Linux port {typeof(MainWindow).Assembly.GetName().Version} · latest CrewChiefV4 {latest}";
                }
            }
            catch (Exception error)
            {
                Append($"could not check the CrewChiefV4 release: {error.Message}");
            }
        }

        private void OpenSoundsFolder()
        {
            var directory = LanguagePacks.UserSoundsDirectory;
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo("xdg-open", directory) { UseShellExecute = false });
            }
            catch (Exception error)
            {
                Append($"could not open {directory}: {error.Message}");
            }
        }

        /// <summary>
        /// Offered once when LMU exports no buffers: one button closes the game, installs and
        /// enables the Wine shared memory plugin, then asks the user to start LMU again.
        /// </summary>
        private async void OfferLmuSetup()
        {
            if (lmuSetupOffered)
            {
                return;
            }
            lmuSetupOffered = true;

            if (Program.SmokeTest)
            {
                Console.WriteLine("smoke-test: was offered LMU telemetry setup (close LMU, install and enable the plugin)");
                var preview = new LmuSetupWindow();
                preview.Show(this);
                DispatcherTimer.RunOnce(preview.Close, TimeSpan.FromMilliseconds(800));
                Console.WriteLine("smoke-test: LMU setup dialog rendered");
                return;
            }

            var dialog = new LmuSetupWindow();
            var accepted = await dialog.ShowDialog<bool>(this);
            if (!accepted)
            {
                Append("LMU telemetry setup skipped; Wheelgun keeps checking for buffers.");
                return;
            }

            var progress = new Progress<string>(Append);
            try
            {
                var result = await ProtonSupport.SetupAsync(progress);
                Append(result);
                statusText.Text = "LMU is set up — start Le Mans Ultimate again";
                statusText.Foreground = Avalonia.Media.Brushes.Goldenrod;
            }
            catch (Exception error)
            {
                Append($"LMU setup failed: {error.Message}");
            }
        }

        /// <summary>
        /// Installs the Wine shared memory plugin into LMU. The game is usually running when
        /// the user clicks this, so the install waits for it to close before touching files.
        /// </summary>
        private async void OnInstallLmuPlugin(object sender, RoutedEventArgs e)
        {
            installLmuPluginMenuItem.IsEnabled = false;
            var progress = new Progress<string>(Append);
            try
            {
                Append("Installing the LMU shared memory plugin; waiting for Le Mans Ultimate to close…");
                var result = await ProtonSupport.InstallWinePluginAsync(progress, waitForGameExit: true);
                Append(result);
                Append("Then enable plugins in LMU: Settings → Gameplay → Extra → Enable plugins, and restart the game.");
            }
            catch (Exception error)
            {
                Append($"LMU plugin install failed: {error.Message}");
            }
            finally
            {
                installLmuPluginMenuItem.IsEnabled = true;
            }
        }

        private void TestAudio()
        {
            var clip = AudioOutput.FindClip(LanguagePacks.ActiveSoundsDirectory, "voice/acknowledge/radio_check");
            if (clip == null)
            {
                Append("no radio_check clip in the installed sound pack");
                return;
            }
            Append($"playing {clip} via {AudioOutput.Player ?? "no audio player found"}");
            _ = Task.Run(() => AudioOutput.PlayAndWait(clip));
        }

        private void ShowAbout()
        {
            Append("Wheelgun — race engineer console for Linux, a port of CrewChiefV4 (MIT, mr_belowski).");
            Append("Telemetry, language and voice pack downloads run on upstream's protocols.");
            Append($"Settings: {UserSettings.GetUserSettings().SettingsFile}");
            Append($"Sounds: {LanguagePacks.UserSoundsDirectory}");
        }

        private LanguagePack SelectedLanguage => languageCombo.SelectedItem as LanguagePack;

        /// <summary>Fills the language list with installed packs and catalogue downloads.</summary>
        public async Task LoadLanguagesAsync()
        {
            List<LanguagePack> packs;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                packs = await LanguagePacks.AvailableAsync(timeout.Token);
            }
            catch (Exception error)
            {
                Append($"could not read the voice pack catalogue: {error.Message}");
                packs = LanguagePacks.Installed();
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var active = LanguagePacks.ActiveLanguage;
                languageCombo.ItemsSource = packs;
                var selected = packs.FirstOrDefault(p => p.Installed
                                 && string.Equals(p.Code, active, StringComparison.OrdinalIgnoreCase))
                               ?? packs.FirstOrDefault(p => p.Installed)
                               ?? packs.FirstOrDefault();
                languageCombo.SelectedItem = selected;
                UpdateLanguageStatus(selected);
                Console.WriteLine($"languages: {packs.Count} listed, active '{selected?.Code ?? "none"}'");
            });
        }

        private void OnLanguageSelected()
        {
            var pack = SelectedLanguage;
            UpdateLanguageStatus(pack);
            if (pack != null && pack.Installed)
            {
                LanguagePacks.ActiveLanguage = pack.Code;
                _ = RefreshPacksAsync();
            }
        }

        private void UpdateLanguageStatus(LanguagePack pack)
        {
            if (pack == null)
            {
                languageStatusText.Text = "—";
                return;
            }

            languageStatusText.Text = pack.Describe();
            if (pack.Installed)
            {
                downloadLanguageButton.Content = pack.LatestVersion != null && pack.LatestVersion != pack.Version
                    ? "Update"
                    : "Reinstall";
            }
            else
            {
                downloadLanguageButton.Content = "Download";
            }
            downloadLanguageButton.IsEnabled = !languageBusy;
        }

        private async void OnDownloadLanguageClicked(object sender, RoutedEventArgs e)
        {
            var pack = SelectedLanguage;
            if (pack == null || languageBusy)
            {
                return;
            }

            languageBusy = true;
            downloadLanguageButton.IsEnabled = false;
            installLanguageButton.IsEnabled = false;
            var progress = new Progress<string>(message =>
            {
                languageStatusText.Text = message;
                Append(message);
            });

            try
            {
                var installed = await LanguagePacks.DownloadAsync(pack.Code, progress);
                Append($"Voice pack ready: {installed.Describe()}");
                await LoadLanguagesAsync();
                await RefreshPacksAsync();
            }
            catch (Exception error)
            {
                Append($"voice pack download failed: {error.Message}");
                UpdateLanguageStatus(pack);
            }
            finally
            {
                languageBusy = false;
                downloadLanguageButton.IsEnabled = true;
                installLanguageButton.IsEnabled = true;
            }
        }

        private async void OnInstallLanguageClicked(object sender, RoutedEventArgs e)
        {
            if (languageBusy)
            {
                return;
            }

            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Install a Wheelgun language / voice pack",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Wheelgun voice pack") { Patterns = new[] { "*.zip" } },
                },
            });
            if (files.Count == 0)
            {
                return;
            }

            var path = files[0].TryGetLocalPath();
            if (path == null)
            {
                Append("could not read the selected file");
                return;
            }

            languageBusy = true;
            downloadLanguageButton.IsEnabled = false;
            installLanguageButton.IsEnabled = false;
            try
            {
                var progress = new Progress<string>(message =>
                {
                    languageStatusText.Text = message;
                    Append(message);
                });
                var installed = LanguagePacks.InstallZip(path, null, progress);
                Append($"Voice pack installed: {installed.Describe()}");
                await LoadLanguagesAsync();
                await RefreshPacksAsync();
            }
            catch (Exception error)
            {
                Append($"voice pack install failed: {error.Message}");
            }
            finally
            {
                languageBusy = false;
                downloadLanguageButton.IsEnabled = true;
                installLanguageButton.IsEnabled = true;
            }
        }

        /// <summary>The Windows app's first-run "what should I call you?" step.</summary>
        public async Task PromptForNameAsync()
        {
            Console.WriteLine("first run: asking what to call the driver");
            var dialog = new NamePromptWindow(MyName.Name);
            var name = await dialog.ShowDialog<string>(this);
            if (!string.IsNullOrWhiteSpace(name))
            {
                MyName.Name = name;
                UpdateGreeting();
                Append(MyName.Greeting());
            }
        }

        /// <summary>Upstream's messages_volume / background_volume, applied live to playback.</summary>
        private void ApplyVolumeSettings()
        {
            var messages = messagesVolumeSlider.Value;
            var background = backgroundVolumeSlider.Value;
            AudioOutput.Volume = messages;
            AudioOutput.BackgroundVolume = background;
            messagesVolumeLabel.Text = $"MESSAGES VOLUME {messages * 100:0}%";
            backgroundVolumeLabel.Text = $"BACKGROUND VOLUME {background * 100:0}%";

            DispatcherTimer.RunOnce(() =>
            {
                UserSettings.GetUserSettings().Set("messages_volume", Math.Round(messages, 2));
                UserSettings.GetUserSettings().Set("background_volume", Math.Round(background, 2));
            }, TimeSpan.FromMilliseconds(400));
        }

        private void UpdateGreeting()
        {
            subtitleText.Text = MyName.IsSet
                ? $"Hello, {MyName.Name} — Linux port race engineer console"
                : "Linux port — race engineer console";
        }

        /// <summary>Fills the window with sample data (used by --smoke-test and --screenshot).</summary>
        public void LoadDemoState()
        {
            gameCombo.SelectedItem = Games.Find("lmu") ?? gameCombo.SelectedItem;
            Apply(new TelemetrySnapshot
            {
                SpeedKmh = 213.4f,
                Gear = 4,
                Rpm = 6691,
                FuelLitres = 19.8f,
                FuelPercent = 20f,
                Position = 5,
                Lap = 3,
                RaceState = 2,
                SessionState = 5,
                GameState = 2,
                SessionLabel = "race",
                Frames = 18432,
                ReceivedAt = DateTime.Now,
                GapAheadSeconds = 0.9,
                GapBehindSeconds = 4.6,
                BestLapTimeSeconds = 101.2,
                SessionTimeRemaining = 780,
                TyreCelsius = new[] { 88.0f, 91.0f, 79.0f, 81.0f },
            });
            Append("Connected: Project CARS 2 UDP on port 5606");
            Append("Telemetry 60 Hz, 12 participants, race session");
            Append("[info] Car ahead, 0.9 seconds. You're in his gearbox.");
        }

        private void OnStartClicked(object sender, RoutedEventArgs e)
        {
            var port = portBox.Value.HasValue ? (int)portBox.Value.Value : 5606;
            UserSettings.GetUserSettings().Set("udp_data_port", port);
            BeginListening(port);
        }

        /// <summary>Starts the selected telemetry source and switches the window into the running state.</summary>
        public void BeginListening(int port)
        {
            var game = gameCombo.SelectedItem as GameEntry;
            if (game == null)
            {
                return;
            }
            if (!game.Supported)
            {
                statusText.Text = $"{game.Name} — not ported yet";
                statusText.Foreground = Avalonia.Media.Brushes.OrangeRed;
                Append($"{game.Name} is in CrewChiefV4's game list, but its telemetry reader is not ported to Linux yet.");
                Append("Working today: Automobilista 2 and Project CARS 2 (UDP), Le Mans Ultimate (shared memory).");
                return;
            }

            var isLmu = game.Transport == "lmu";
            session = isLmu ? (ITelemetrySource)new LMUSession() : new TelemetrySession();
            if (session is LMUSession lmuSession)
            {
                lmuSession.SetupRequired += () =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(OfferLmuSetup);
            }
            session.Updated += OnTelemetry;
            session.Log += OnSessionLog;
            engineer = new RaceEngineer((clips, description, urgent) =>
            {
                // A message is a sequence of clip folders (a number is several), played in
                // order. Urgent messages are the spotter: they interrupt instead of queueing.
                var files = new List<string>();
                var missing = new List<string>();
                foreach (var clip in clips)
                {
                    var file = AudioOutput.FindClip(LanguagePacks.ActiveSoundsDirectory, clip);
                    if (file == null)
                    {
                        missing.Add(clip);
                    }
                    else
                    {
                        files.Add(file);
                    }
                }

                var played = false;
                if (urgent)
                {
                    played = AudioOutput.PlayUrgentFiles(files);
                }
                else
                {
                    foreach (var file in files)
                    {
                        played |= AudioOutput.Play(file);
                    }
                }

                // Log every call, played or not: a missing clip in the installed pack was
                // indistinguishable from the engineer deciding to stay silent.
                var line = $"engineer{(urgent ? " (spotter)" : string.Empty)}: {description}";
                if (missing.Count > 0)
                {
                    line += $" — clip{(missing.Count > 1 ? "s" : string.Empty)} not found in " +
                            $"{LanguagePacks.ActiveSoundsDirectory} or audio stopped: {string.Join(", ", missing)}";
                }
                Console.WriteLine(line);
                OnSessionLog(line);
                return played;
            });

            statusText.Text = "Starting…";
            session.Start(port);

            startButton.IsEnabled = false;
            stopButton.IsEnabled = true;
            startMenuItem.IsEnabled = false;
            stopMenuItem.IsEnabled = true;
            gameCombo.IsEnabled = false;
            portBox.IsEnabled = !isLmu;
            askGapButton.IsEnabled = true;
            askFuelButton.IsEnabled = true;
            askTyresButton.IsEnabled = true;
            askTimeButton.IsEnabled = true;
            if (!Program.SmokeTest)
            {
                AudioOutput.Start();
                AudioOutput.PlayClip(LanguagePacks.ActiveSoundsDirectory, "voice/acknowledge/radio_check");
            }

            // Attach after audio exists so a session that is already moving can still speak.
            session.Updated += engineer.OnSnapshot;

            statusText.Text = isLmu ? "Wheelgun running — shared memory" : $"Wheelgun running — udp {port}";
            statusText.Foreground = Avalonia.Media.Brushes.Goldenrod;
            Append(isLmu
                ? $"Wheelgun started. Reading LMU shared memory from {rF2SharedMemory.SharedMemoryFiles.Directory}."
                : $"Wheelgun started. Listening on udp {port}.");
            Append("This starts Wheelgun's engineer and audio only; it never launches or closes your game.");
        }

        private void OnStopClicked(object sender, RoutedEventArgs e)
        {
            if (engineer != null)
            {
                if (session != null)
                {
                    session.Updated -= engineer.OnSnapshot;
                }
                engineer = null;
            }
            session?.Stop();
            session?.Dispose();
            session = null;
            startButton.IsEnabled = true;
            stopButton.IsEnabled = false;
            startMenuItem.IsEnabled = true;
            stopMenuItem.IsEnabled = false;
            gameCombo.IsEnabled = true;
            portBox.IsEnabled = true;
            askGapButton.IsEnabled = false;
            askFuelButton.IsEnabled = false;
            askTyresButton.IsEnabled = false;
            askTimeButton.IsEnabled = false;
            AudioOutput.Stop();
            statusText.Text = "Wheelgun stopped — game left running";
            statusText.Foreground = Avalonia.Media.Brushes.Gray;
            Append("Wheelgun stopped. Your game keeps running.");
        }

        private string lastSessionLabel;

        private void OnTelemetry(TelemetrySnapshot snapshot)
        {
            if (snapshot.Frames == 1)
            {
                Console.WriteLine("ui: first telemetry frame received");
                OnSessionLog($"telemetry: {snapshot.SessionLabel}, P{snapshot.Position}, lap {snapshot.Lap}, " +
                             $"{snapshot.SpeedKmh:0} km/h, fuel {snapshot.FuelPercent:0}%");
            }
            if (snapshot.SessionLabel != lastSessionLabel)
            {
                lastSessionLabel = snapshot.SessionLabel;
                OnSessionLog($"telemetry: session is now {snapshot.SessionLabel}");
            }
            if ((DateTime.Now - lastRender).TotalMilliseconds < 80)
            {
                return;
            }
            lastRender = DateTime.Now;
            Dispatcher.UIThread.Post(() => Apply(snapshot));
        }

        private void Apply(TelemetrySnapshot snapshot)
        {
            frames = snapshot.Frames;
            speedText.Text = $"{snapshot.SpeedKmh:F0}";
            gearText.Text = snapshot.Gear switch
            {
                -1 => "R",
                0 => "N",
                _ => snapshot.Gear.ToString(),
            };
            rpmText.Text = $"{snapshot.Rpm:F0}";
            fuelText.Text = snapshot.FuelLitres > 0 ? $"{snapshot.FuelLitres:F1} l" : "—";
            positionText.Text = snapshot.Position > 0 ? $"P{snapshot.Position}" : "—";
            lapText.Text = snapshot.Lap > 0 ? snapshot.Lap.ToString() : "—";
            sessionText.Text = snapshot.SessionLabel;
            // The gap that matters: the car ahead, or the car chasing you when leading.
            gapText.Text = TelemetryFormat.Gap(
                snapshot.Position == 1 ? snapshot.GapBehindSeconds : snapshot.GapAheadSeconds);
            bestLapText.Text = TelemetryFormat.Lap(snapshot.BestLapTimeSeconds);
            tyresText.Text = TelemetryFormat.Tyres(snapshot.TyreCelsius);
            sessionTimeText.Text = TelemetryFormat.SessionTime(snapshot.SessionTimeRemaining);

            statusText.Text = $"Receiving telemetry · {snapshot.Frames} frames";
            statusText.Foreground = Avalonia.Media.Brushes.LightGreen;
            footerText.Text =
                $"Last frame {snapshot.ReceivedAt:HH:mm:ss} · race state {snapshot.RaceState} · " +
                $"session {snapshot.SessionState} · game {snapshot.GameState}" +
                (snapshot.InPits ? " · in pits" : string.Empty);
        }

        private void OnSessionLog(string line) =>
            Dispatcher.UIThread.Post(() => Append(line));

        /// <summary>
        /// The Windows app gets these reports from voice commands ("what's the gap?"); the
        /// speech recogniser is not ported, so the window asks on the driver's behalf.
        /// </summary>
        private void AskEngineer(EngineerReport report)
        {
            if (engineer == null)
            {
                Append("Press Start so the engineer has telemetry to read.");
                return;
            }
            engineer.Report(report);
        }

        private void Append(string line)
        {
            if (logBox == null)
            {
                return;
            }
            var entry = $"{DateTime.Now:HH:mm:ss}  {line}";
            logBox.Text = string.IsNullOrEmpty(logBox.Text) ? entry : logBox.Text + Environment.NewLine + entry;
            logBox.CaretIndex = logBox.Text.Length;
        }
    }
}
