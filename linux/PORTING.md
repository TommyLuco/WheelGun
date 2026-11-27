# CrewChiefV4 on Linux

This port ships as **Wheelgun** — the pit crew's wheel gun: short, mechanical and
Linux-native. Only the user-visible name, the window icon and the docs use it; the
assemblies, namespaces, launcher scripts and `~/.config/crewchief-linux` keep their
CrewChiefV4 names so existing settings and the compiled upstream sources stay intact.

Upstream: https://gitlab.com/mr_belowski/CrewChiefV4 (MIT), cloned into `../upstream`.
This directory builds upstream's source for `net8.0` on Linux.

Two frontends sit on the same ported core:

| Project | Purpose |
| --- | --- |
| `CrewChiefV4.Linux.Core.csproj` | Upstream's telemetry code, compiled for Linux |
| `CrewChiefV4.Linux.csproj` | Headless CLI (`./crewchief-linux`) |
| `gui/CrewChiefV4.Linux.Gui.csproj` | Avalonia desktop app (`./crewchief-gui`) |
| `install.sh` | User install: build, icons, desktop entry, `wheelgun` launcher |
| `packaging/wheelgun.desktop` | Menu entry template (the installer rewrites `Exec`) |

## Run

```
./crewchief-gui                    # desktop app; press Start to listen on udp 5606
./crewchief-gui --auto-start       # listen immediately
./crewchief-linux                  # headless CLI, prints decoded frames
make -C linux/mock                 # build the C mock (gcc, no dependencies)
./linux/mock/wheelgun-mock         # scripted race to udp 5606 (separate terminal)
```

In AMS2 / Project CARS 2: Options → System → UDP Frequency 1, UDP Protocol Version
"Project CARS 2". The games can run under Proton; they send to localhost like any app.

## Install

```bash
./install.sh                    # ~/.local: app, icons, menu entry, `wheelgun` command
./install.sh --prefix ~/apps    # elsewhere; the binary lands in <prefix>/bin
./install.sh --uninstall        # removes the app, icons, entry and launcher
```

The first run publishes the GUI self-contained for linux-x64 (~98 MB), so the
installed copy needs no SDK or runtime at launch; later runs reuse the build
cache. The installer also links `sounds/` to the checkout's upstream packs when
they are there, writes `wheelgun.desktop` (Games), and installs the hicolor
icons, so the app starts from the menu or as `wheelgun`. Settings and voice
packs stay in `~/.config/crewchief-linux`.

`Program.BuildAvaloniaApp` pins the Wayland app id to `wheelgun`, matching the
desktop entry, the launcher name and the window class; the alternative was the
assembly name, which resolves to no icon in the taskbar.

Icon sources: `assets/wheelgun.svg` is the 1024px master (headset, boom mic and
the engineer's voice), `assets/icons/wheelgun-{16..512}.png` are the rendered
sizes the installer copies, and `linux/gui/Assets/wheelgun.png` is the window
icon.

## Le Mans Ultimate (Proton)

Select "Le Mans Ultimate" in the GUI (or pass `--lmu`), then Start. No UDP port is used:
LMU only publishes telemetry through `rFactor2SharedMemoryMapPlugin` into Windows named
memory, and Wine keeps that inside the prefix. The game therefore needs a plugin build or
bridge that exports the mappings to `/dev/shm`, where this port reads them:

- `schlegp/rF2SharedMemoryMapPlugin_Wine` — Wine-specific build of the official plugin;
- or a bridge such as winecarte, `simshmbridge` or Datalink, which re-publish the
  buffers as files.

Under Proton a Windows plugin's named mappings are **not** visible by name: Wine backs them
with random `/dev/shm/u0-Shm_*` files inside the prefix. That is why an LMU install with no
Plugins folder shows no buffers even while the game runs. The Wine fork of the plugin (or a
bridge) creates POSIX shared memory with stable names instead. The port diagnoses and can
install that:

    ./crewchief-linux --lmu-doctor               # install, prefix, plugins, /dev/shm exports
    ./crewchief-linux --install-lmu-plugin       # close LMU first; installs the Wine fork
    ./crewchief-linux --install-lmu-plugin --wait  # wait for LMU to close, then install

Starting Crew Chief on LMU with no exported buffers now offers a one-button setup in the GUI:
**Close LMU and set it up**. It closes the game (SIGTERM, escalating after 20 seconds),
installs and enables the plugin, and asks you to start LMU again; the reader keeps polling and
connects when the buffers appear. The same flow is available as `--lmu-setup`, and
Downloads → Install LMU telemetry plugin does the install alone (waiting for the game first). While buffers are missing the reader stops
retrying every frame, so the console says once why nothing is available instead of
repeating a generic init failure.

After installing, turn on plugins in LMU (Settings → Gameplay → Extra → Enable plugins) and
restart the game. The reader accepts all three naming schemes because the layouts are
byte-identical: `$LMU.3.8.SMMP_*$`, `$rF2.3.8.SMMP_*$` and the legacy `$rFactor2SMMP_*$`,
plus versions with the dollar signs stripped.

Expected names (LMU 3.8 layout used by upstream):

    /dev/shm/$LMU.3.8.SMMP_Telemetry$
    /dev/shm/$LMU.3.8.SMMP_Scoring$
    /dev/shm/$LMU.3.8.SMMP_Rules$
    /dev/shm/$LMU.3.8.SMMP_Extended$

`CREWCHIEF_SHM_DIR` overrides the directory. The reader prints exactly which buffer is
missing if the plugin is not exporting, and keeps retrying while the window stays open.

Verify the path without the game (writes buffers from upstream's own structs, reads them
back, then deletes them):

    ./crewchief-linux --lmu-selftest        # PASS: LMU shared memory decoded
    ./crewchief-linux --lmu-selftest --keep # leave them for a GUI test
    ./crewchief-gui --lmu --auto-start

While LMU is running, `./crewchief-linux --lmu-dump` shows what the engineer sees: the
player car LMU reports, the decoded session/position/lap/speed/fuel and the clip (if any)
the rules would speak. Online sessions do not always set `mIsPlayer`, so the decoder also
accepts LMU's local-control flag (`mControl == 0`) and falls back to scoring velocity when
the telemetry buffer lags.

## Audio and Start/Stop

"Start Crew Chief" starts Crew Chief itself: the telemetry session and the audio engine. It
never launches, focuses or closes the game — the game is started separately, exactly like
the Windows app. "Stop Crew Chief" stops telemetry and kills the current clip; the game is
left running. The port contains no process launch or kill of any sim.

Audio is the one Windows subsystem that could not be reused: upstream plays through
NAudio/WASAPI. `Port/AudioOutput.cs` feeds the same sound-pack WAVs to PipeWire
(`pw-play`), PulseAudio (`paplay`) or `ffplay`, with a queue and a stop that kills the
current player process tree. The sound pack clips are folders of numbered WAVs
(`voice/acknowledge/radio_check/3.wav`), so a clip name resolves to a random variant, as
upstream does.

The downloads card carries the two volume controls from upstream's properties:
`messages_volume` (Crew Chief/spotter, default 1) and `background_volume` (default 0.3).
The sound pack ships inside the checkout (`upstream/CrewChiefV4/sounds`, English, ~2 GB), so
the pack row reports it as bundled rather than downloaded and offers **Download to my
settings** (the 548 MB base pack) to copy it into `~/.config/crewchief-linux/sounds`.
**Test voice** next to the volume slider plays the same acknowledgement clip Start uses and
logs the exact WAV path, so a silent machine can be told apart from a missing pack.

The message volume is applied per stream — `pw-play --volume 0-1`, `paplay --volume 0-65536`,
`ffplay -volume 0-100` — and takes effect on the next clip. The background volume is stored
for background sounds; the port does not play any yet.

Starting Crew Chief plays the `voice/acknowledge/radio_check` clip from the active pack.

### Race engineer

The Windows event system is not ported; `linux/Port/RaceEngineer.cs` is a smaller engineer
built on the live telemetry stream. It speaks real numbers (lap times, gaps, fuel per lap,
tyre temperatures) rather than only fixed phrases, using `Port/NumberReader.cs` and the
pack's own `voice/numbers` recordings. English only: the other languages have their own
number readers upstream, which are not ported.

- green flag (race) or "okay, you're in" (practice/qualify; immediately on connect)
- a call on every completed lap with the time: first lap, new personal best,
  within a tenth, a good lap, a few tenths off, or off the self pace
  (`lap_times/…`)
- gap to the car ahead (`timings/gap_in_front_is_now`), or the car behind when
  leading, every 30 s during a race. When the gap has moved at least half a second
  the increasing/decreasing recording is used **instead of** the plain lead-in,
  because those clips end with "the gap is now" and expect the new number after
  them; an unchanged gap is not repeated until the next full window
- position changes (`position/pN`), throttled to one every 8 seconds
- fuel: samples the tank at each lap start, then says litres per lap, how many laps
  the tank holds (`fuel/laps_remaining` is the tank's range, not the race distance)
  and, when genuinely short, how many litres are needed to get to the end. Range is
  judged in laps, never as a percentage of the tank: `fuel/about_to_run_out` ("running
  on fumes") is only said when the tank holds less than a lap, and "fuel tight" only
  when it holds less than the laps the race has left, so two laps of fuel on the last
  lap is quiet. The race's remaining laps are counted from the leader, because the
  flag falls when the leader finishes; in LMU's timed races the lap count comes from
  the session clock and the recent lap time, because there is no lap limit
- tyre temperatures: cold-tyre warning on the out lap, cooking fronts/rears above
  112 °C with a 60 s throttle and hysteresis, worn fronts/rears/all round at 80 %,
  plus on-demand front/rear averages and wear
- timers: ten/five/two minutes left and one minute left, half distance, two laps to
  go, and the last lap for both lap-limited and timed races. The last lap is the
  driver's own: in a lap-limited race it is announced at the player's lap line, never
  when the leader starts theirs (a lapped car is not on its final lap then), and in a
  timed race when the player starts a lap the clock cannot fit another lap into,
  judged against their own best lap rather than the moment the clock drops below an
  average lap. A new session clears the countdown and fuel flags, so a second race
  gets its calls too
- spotter: cars alongside from the world positions in the buffers (`spotter/car_left`,
  `car_right`, `in_the_middle`, `three_wide_on_*`, `still_there`, `clear_all_round`).
  The zone is sized for LMU's cars (4.6 m long, 2.0 m wide) rather than upstream's rF2
  3.5 x 1.8 m, and these calls are **urgent**: they cut off whatever is playing and jump
  the audio queue, because a "car left" that arrives after the corner is worse than an
  interrupted fuel report
- flags: full-course yellow and the return to green, local sector yellows, the
  safety car phase, and the finish (win, podium or finish position)
- lap quality: sector 1 and 2 bests are tracked every lap and mentioned when both are
  fastest on a new best lap, and a lap that is the fastest of the race says so
- blue flag (`flags/blue_flag`) and penalties (`penalties/you_have_a_penalty` on a
  new outstanding penalty, `penalties/penalty_served` when it clears)

Because the Windows app's speech recogniser is not ported, the window's console card has
**Ask the engineer**: Gap, Fuel, Tyres and Time left. Each button calls the same rules and
speaks immediately; `acknowledge/no_data` answers a question the game cannot answer yet
(no gap, no tyre temperatures).

Every message is logged as `engineer: …` in the window, with the clip folders it played and
a line naming any clip missing from the installed pack, so a silent session can be told
apart from a missing clip. The window also logs the first telemetry frame (session,
position, speed, fuel) and any session change, so it is visible that the engineer is
reading the game. `--engineer-test` replays a synthetic race through every rule without a
game or audio device and fails if any clip it wants is missing from the pack;
`--lmu-dump` decodes the live `/dev/shm` buffers once, printing the raw player car, the
decoded snapshot (gaps, best lap, tyres, session time, pits), the flag/game-phase state,
sector times, tyre wear/pressures, world position, the whole field with its world
positions, and the call the engineer would make for that frame. It is the check to run
while the game is up when a session feels quiet.

A live LMU practice session (25 cars) confirms the buffers carry all of it: every
opponent's world position, the player's position and heading, gaps, track length, air and
track temperature, fuel, tyre wear and virtual energy. Two LMU quirks surfaced there and
are handled: a timed session reports `mMaxLaps = 2147483647` (treated as "no lap limit"),
and `mSectorFlag` holds values other than rF2's pending flag (`11` was seen), so only a
`1` is treated as a local yellow.

The live telemetry card shows the same numbers the engineer uses: position, lap, gear, rpm,
fuel, front/rear tyre temperatures, the gap that matters (ahead, or behind when leading),
best lap and time left. Values the game has not published show as `—` rather than zero.

    ./crewchief-linux --audio-test   # plays a radio check and a spotter clip, exercises
                                     # start/stop and the urgent (interrupting) queue

## Desktop window

The GUI uses Avalonia 12.1 with the `Avalonia.Wayland` backend: it talks to the compositor
natively and falls back to X11 only when no Wayland socket is usable. `UsePlatformDetect()`
alone never selects Wayland, which is why earlier builds ran under XWayland. The window
prints the environment and platform settings at startup, and the port is checked both ways
(`DISPLAY` unset → Wayland, `WAYLAND_DISPLAY` unset → X11).

On first run the port asks *"What should I call you?"*, the same question the Windows app
asks, and stores the answer as `my_name`; `File → Set your name…` changes it later. The game
selector is built from upstream's own `GameDefinition.csv` (40 entries), so it lists the same
games as the Windows console. Games whose telemetry reader is not ported yet are selectable
but explain themselves instead of starting. Working today: Automobilista 2, Project CARS 2
(UDP) and Le Mans Ultimate (shared memory).


The main window follows the Windows console: menu bar (File, Downloads, View, Help), game
and UDP controls with Start/Stop, a downloads dashboard, live telemetry and the console.
The window opens at 1060x880 (minimum 900x640); the telemetry card scrolls if the screen is
shorter, and the console card carries the Ask the engineer buttons.

The dashboard is the Windows app's three-pack update area, wired to CrewChief's real
catalogue and the same version files upstream uses:

| Pack | Version file | Incremental selection |
| --- | --- | --- |
| Sound Pack | `sounds/sound_pack_version_info.txt` | newest `update-pack` whose `updates-from-version` is ≤ installed |
| Driver Names | `sounds/driver_names/driver_names_version_info.txt` | same |
| Personalisations | `sounds/personalisations/personalisations_version_info.txt` | same |

Each row shows "up to date" / "press to download" / "not installed", disables its button
when there is nothing newer, and drives a progress bar while the zip streams into
`~/.config/crewchief-linux/sounds`. The same logic is available headlessly:

    ./crewchief-linux --packs
    ./crewchief-linux --download-pack drivers
    ./crewchief-linux --install-pack personalisations pack.zip 148

`Downloads → Check for updates` refreshes the packs and reports the latest Crew Chief
release from the update XML in the header.

## Languages and voice packs

CrewChief's language support is carried by its voice packs. A pack is a `sounds` folder
containing `sound_pack_language.txt` (`en`, `it`, `pt-br`, …) and
`sound_pack_version_info.txt`; upstream reads that file to pick the voice set, the number
reader and language-specific phrases. The port uses the same layout:

    ~/.config/crewchief-linux/sounds/            installed pack (sound_pack_language.txt here)
    upstream/CrewChiefV4/sounds/                 bundled pack used until one is installed

The GUI's LANGUAGE / VOICE PACK row lists installed languages plus everything in
CrewChief's own update catalogue (`https://thecrewchief.org/downloads.php?do=downloadxml`,
`<sounds language="...">` sections, cached at `~/.config/crewchief-linux/update_catalog.xml`).
**Download** fetches the language's base pack, **Install from file…** takes a community
language pack zip — either with a top-level `sounds/` folder or with its contents at the
root. Both install into the user sounds folder, write `sound_pack_language.txt`, and record
the choice as `sound_pack_language` in the settings file.

CrewChief publishes English in its catalogue; other languages (Italian, German, French,
Spanish, Portuguese) are community packs installed from a zip, exactly as on Windows. The
port stores and selects them, but the audio engine and number readers are not ported yet,
so nothing is spoken until those land.

Headless equivalents:

    ./crewchief-linux --languages
    ./crewchief-linux --install-language ~/Downloads/pack.zip

## Upstream files compiled as-is

    AllGames/GameDataReadException.cs
    PCars2/enums.cs
    PCars2/PCars2Struct.cs
    PCars2/PCars2UDPTelemetryDataStruct.cs
    PCars2/PCars2SharedMemoryReader.cs
    PCars2/PCars2UDPreader.cs
    LMU/LMUData.cs
    LMU/LMUSharedMemoryReader.cs
    RF2/MappedBuffer.cs
    RF2/RF2SharedMemoryReader.cs

## Linux replacements

| Upstream | Replacement | Why |
| --- | --- | --- |
| `AllGames/GameDataReader.cs` | `Port/GameDataReader.cs` | The base class is welded to the WinForms console, the `DataFiles` Windows layout and CrewChief trace hooks. Same abstract surface; dump/replay uses JSON instead of `BinaryFormatter`. |
| `Logging.cs` | `Port/Log.cs` | Upstream logs into the WinForms console and talks to toast notifications and `Properties.Settings`. |
| `UserSettings.cs` | `Compat/UserSettingsCompat.cs` | Same `getInt`/`getString`/`getBool` surface backed by `~/.config/crewchief-linux/settings.json`. |
| `Utilities.cs` (partial) | `Compat/UtilitiesCompat.cs` | Only `ResolveDataFile` and small file helpers are needed by the data path. |
| `UserInterface/` (WinForms) | `gui/` (Avalonia) | WinForms cannot run on Linux. The Avalonia window mirrors the console: game selector, UDP port, Start/Stop, live telemetry, console log. |
| — | `Port/TelemetrySession.cs` | Background session that runs the reader and publishes decoded frames to a frontend. |
| `MemoryMappedFile.OpenExisting` | `Port/SharedMemoryFiles.cs` | Windows named mappings are invisible to a native Linux process; opens the exported `/dev/shm` file instead. |
| — | `Port/LMUSession.cs` | Selects the player's car out of the rF2/LMU buffers (speed, gear, RPM, fuel, place, lap, session, gaps, best lap, tyre/brake temperatures, pit state, session clock) and publishes snapshots. |
| `NumberReaderEn.cs` | `Port/NumberReader.cs` | Upstream's number readers depend on `Events/`, `Audio/` and `Configuration`; this keeps its English clip scheme for integers, one-decimal values and lap times. |
| — | `Port/TelemetryFormat.cs` | The lap/gap/tyre/session display strings the window, the console and the dump command share. |
| `NoisyCartesianCoordinateSpotter` | `Port/Spotter.cs` | Same geometry (player heading, opponent world positions, car length/width, hysteresis), tuned to LMU's 4.6 x 2.0 m cars and played through an interrupting urgent path; no car-class settings or oval mode. `Spotter.Probe` is the stateless version `--lmu-dump` prints. |
| `RF2GameStateMapper` | `Port/RF2GameStateMapperCompat.cs` | Stands in for the unported mapper's plugin-verification flag. |
| `UserInterface/SoundPacks.cs` + `Audio/SoundPackVersionsHelper.cs` | `Port/LanguagePacks.cs` | The WinForms sound-pack downloader is welded to the UI; the port keeps the same catalogue, pack layout and `sound_pack_language` semantics in a headless manager the GUI and CLI share. |

Both executables set `EnableUnsafeBinaryFormatterSerialization` because upstream's
`StructHelper.Clone` uses `BinaryFormatter`; without the switch every frame throws at
runtime on .NET 8.

## Patches applied to upstream files

Each is marked with `// LINUX PORT` in the source.

1. `PCars2UDPTelemetryDataStruct.cs`: `sParticipantInfo` and `sTimingsData` are now
   `[StructLayout(LayoutKind.Sequential, Pack = 1)]`. Without packing, .NET lays each
   32-byte participant entry out as 36 bytes (1192 for the struct), the 993-byte frame
   slice no longer covers it, and marshalling leaves the by-value arrays null.
2. `PCars2UDPTelemetryDataStruct.cs`: `UDPPacketSizes` corrected to the marshalled sizes
   (telemetry 556, participants 1136, timings 1059, time stats 1040). The old constants
   predate the tick counter the sims append.
3. `PCars2Struct.cs`: the UDP telemetry merge never copied `mRpm`; it does now.
4. `PCars2Struct.cs`: the timings merge writes `mPitSchedules`, `mHighestFlagColours`
   and `mHighestFlagReasons`, but only the shared-memory reader allocated them. Over
   UDP every timings packet threw a `NullReferenceException`. They are allocated in the
   merge now.
5. `RF2/MappedBuffer.cs`: `Connect()` opens the exported `/dev/shm` buffer, and views are
   created read-only (a read-write view on a read-only mapping throws).
6. `RF2/RF2SharedMemoryReader.cs`, `LMU/LMUData.cs`: LMU mode only. The reader was
   compiled against `LMUConstants` instead of `rFactor2Constants`, and the LMU structs
   already lived in `rF2SharedMemory.LMUData` with rF2 constants reached through the
   enclosing namespace; RF2Data's duplicate struct set is not compiled in.

## Verified

- `--sizes` reports marshalled layouts matching the wire format.
- Live decode of mock AMS2 packets: speed, gear, RPM, fuel, position, lap, race/session
  state, no exceptions.
- GUI opens on Wayland (1000x700), decodes ~200 frames in 7 s through the real Start
  path, and renders. `--screenshot` renders the window off-screen to PNG.
- LMU: struct sizes match upstream's constants exactly (telemetry 241680, scoring
  75312, rules 45272, extended 10152). The self-test writes those buffers to `/dev/shm`
  from upstream's structs and reads them back through the ported reader, decoding
  180 km/h, gear 4, 6700 rpm, 42 l, P3, lap 7, race.
- LMU in the GUI: `--lmu --auto-start --smoke-test` ran 120 session frames / 118 rendered
  frames from the same buffers.
- Downloads: against the live catalogue the window and `--packs` report sound pack 203
  (up to date), driver names 148 → 149 (download offered), personalisations up to date.
  `--download-pack drivers` fetched `update_149_driver_names.zip` (16 KB) from
  thecrewchief.org, installed it into an isolated sounds folder and bumped the reported
  version to 149.
- Languages: catalogue parsing finds the English pack (v203) from
  thecrewchief.org; installing a synthetic `it` pack and a root-layout `pt-br` pack both
  landed in the user sounds folder, wrote `sound_pack_language.txt`, and persisted
  `sound_pack_language` in settings. No real 1.5 GB pack was downloaded.
- Window runs natively on Wayland (opened with `DISPLAY` unset) and falls back to X11 when
  no Wayland socket is present; the Wayland-only process shows a `wayland-cursor` memfd.
- Game list reads 40 definitions from upstream's CSV, 5 supported.
- The first-run name dialog was not clicked through (headless checks only cover the stored
  name, greeting text and the settings key).
- Audio: `--audio-test` played `voice/acknowledge/radio_check` and `voice/spotter/car_left`
  through `pw-play` at volume 0.25 (exit 0), queued both through the start/stop engine, and
  the urgent spotter clip was accepted while another was playing and interrupted it.
- The installed app is a separate build: `install.sh` publishes a self-contained copy into
  `~/.local/share/wheelgun` and links `~/.local/bin/wheelgun` and the menu entry to it, so
  `./crewchief-gui` (the checkout's build) can be current while `wheelgun` is still the
  pre-change binary. Re-run `./install.sh` after pulling or building to refresh it.
- Volume sliders persist `messages_volume` (1) and `background_volume` (0.3), upstream's
  defaults and keys. A real GUI start spawned `pw-play --volume 0.22` on
  `upstream/CrewChiefV4/sounds/voice/acknowledge/radio_check/1_op_prefix_ok.wav`.
- LMU with the plugin installed: doctor lists `$rFactor2SMMP_Telemetry$`/Scoring/Rules/
  Extended and the GUI decoded a first telemetry frame.
- LMU/Proton: the missing-buffer path raises the setup offer once per session; a smoke run
  confirmed the dialog is offered and renders (with buffers absent and LMU running).
  The close/install path itself was not exercised here, because it would have closed the
  user's running game.
- LMU/Proton: doctor found the native Steam install, the `2399420` prefix and a running
  game with no Plugins folder; `/dev/shm` held only Wine's random `u0-Shm_*` segments.
  The missing-buffer log names all six names it tries and explains the Proton mapping
  situation; LMU start with no plugin logs once, not once per second.
  Self-test passes under both `$LMU.3.8.SMMP_*$` and legacy `$rFactor2SMMP_*$` names.
  The plugin installer itself was not run because LMU was running.
- Engineer: `--engineer-test` replays the synthetic sessions and reports the messages
  with 0 missing clips. It covers lap times with numbers ("one forty point four"), new
  bests, off-pace calls, periodic gaps with the increasing lead-in, cold and cooking tyres,
  fuel per lap / range in laps / litres needed, the ten/five/two/one-minute marks, half
  distance, two to go, last lap, blue flag, penalties, yellow and sector yellows, the
  finish, spotter overlap/three-wide/clear, sector 1+2 bests, fastest lap in the race, a
  timed race with no lap limit, and the four on-demand reports. It also asserts the
  regressions: a lapped driver is not told it is on its last lap when the leader starts
  theirs, a timed race does not call the last lap mid-lap, two laps of fuel on the last lap
  is neither fumes nor tight, and a gap trend is the lead-in to the number with no repeated
  phrase.
- Live LMU (game running, practice, 25 cars): `--lmu-dump` decoded the player and the whole
  field, including 24 opponents with world positions, gaps, a 57-minute session clock,
  13,624 m track length, 28 °C air / 43 °C track, fuel, tyre wear and virtual energy. Once
  the car was moving, tyre temperatures (59/57 °C), pressures (171 kPa), wear and the world
  position filled in, confirming nothing in the buffer path is lost.
- Live LMU, GUI: 293 session/rendered frames, no decode errors. With the car moving the
  engineer logged the practice greeting, a blue flag, a local sector yellow, cold tyres,
  and the spotter's `car_right` then `clear_all_round` against real opponents. Audio was not
  running in that smoke run, so the clips were resolved but not heard; lap, fuel and finish
  calls still could not be exercised in the real game because no race was on.
- PCars2 decode now publishes split-time gaps, personal fastest lap, tyre tread and brake
  temperatures and the session clock from the same race/timings packets; the mock race
  decodes cleanly, and fields the mock does not fill (tyres, gaps) show as `—` rather than
  -273 °C.
- LMU self-test decode: the synthetic buffers have no tyre, gap or clock data, and the
  dump prints `—` for each instead of zero values; scoring's pit flag and best lap are read
  from the player car.
- Window at 1060x880: rendered off-screen with `--screenshot`, showing position, lap, gear,
  rpm, fuel, front/rear tyre temperatures, gap, best lap, time left and the Ask the
  engineer buttons. The telemetry card scrolls below ~820 px of content height; the ask
  buttons were not clicked (no audio device in the headless run).
- Not tested against a real sim; no game was available.

## Not ported yet

- Game state mappers (`GameState/`, `PCars2/PCars2GameStateMapper.cs`, `RF2/RF2GameStateMapper.cs`, 6.2k LOC)
- Events and spotter logic (`Events/`, 48 files / 40k LOC)
- Audio (`Audio/`, NAudio + Windows WASAPI; needs a PipeWire/PulseAudio backend)
- Speech (`SpeechRecogniser.cs` 3.8k LOC on `System.Speech`/`Microsoft.Speech`)
- The rest of the Windows UI: the large properties form, profiles, voice wizard, help
  browser, overlay and VR windows,
  overlay and VR (`GameOverlay.Net`, `VROverlayWindow/`, OpenVR), updater/installer

## Mock race (no game, no Python)

`linux/mock/wheelgun-mock.c` is a single C11 file that streams a scripted AMS2 /
Project CARS 2 race at the real UDP protocol: 10 laps, 12 cars, P5 to P3, fuel
burning down, a yellow flag between 30 s and 40 s. It replaced the Python
prototype (`crewchief_linux/`) that used to live in the repository root, so the
whole tree is C#, C, XAML and shell — there is no Python left to run.

    make -C linux/mock
    ./linux/mock/wheelgun-mock --port 5606            # 20 Hz until Ctrl-C
    ./crewchief-gui --auto-start                      # or the screenshot below
    ./crewchief-linux --port 5606 --duration 10

Options: `--port`, `--host`, `--rate <hz>`, `--duration <secs>`. The layout
constants in the source are the same ones the decoder uses, so a change to the
wire format has to be made on both sides — the mock is the regression test for
the UDP path.
