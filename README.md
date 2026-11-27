# Wheelgun

**A Linux race engineer for Automobilista 2, Project CARS 2 and Le Mans Ultimate.**

Wheelgun is the pit crew's wheel gun: short, mechanical and Linux-native. It is a port of
[CrewChiefV4](https://gitlab.com/mr_belowski/CrewChiefV4) — the Windows crew-chief app —
to .NET 8 on Linux, with a native Avalonia desktop window instead of WinForms.

It reads the sim's telemetry, works out what is happening in the session and speaks it:
lap times, gaps, fuel, tyre temperatures, timers, flags and cars alongside.

![Wheelgun main window](assets/wheelgun-window.png)

## What it does

- **Race engineer** — greets you at the green flag, calls every lap time (personal best,
  within a tenth, off pace), the gap to the car ahead (or behind, when leading), fuel per
  lap and how many laps the tank holds, cold and overheating tyres, tyre wear, ten/five/two
  and one minute warnings, half distance, two laps to go, the last lap, blue flags,
  penalties, yellow flags and the finish.
- **Spotter** — car left, car right, in the middle, three wide, still there, all clear.
  Spotter calls are urgent: they interrupt whatever is playing.
- **Numbers, not just phrases** — spoken lap times, gaps and fuel figures are built from
  the pack's own `voice/numbers` recordings.
- **Ask the engineer** — a button for gap, fuel, tyres and time left. The Windows speech
  recogniser is not ported; these buttons call the same rules and answer immediately.
- **Live telemetry card** — position, lap, gear, rpm, fuel, tyre temperatures, the gap that
  matters, best lap and time left. Values the game has not published show as `—`.
- **Sound pack manager** — the CrewChief catalogue: sound pack, driver names and
  personalisations, each with incremental updates, plus community language packs installed
  from a zip.
- **Audio through PipeWire, PulseAudio or ffplay** — the same WAV clips the Windows app
  plays, with message and background volume sliders.
- **One-button Le Mans Ultimate setup** — installs the Wine build of the rF2 shared-memory
  plugin into the Proton prefix and reads its buffers from `/dev/shm`.

The full feature list, the porting decisions and what is still missing live in
[`linux/PORTING.md`](linux/PORTING.md).

## Requirements

- Linux x86-64 with a Wayland or X11 desktop session
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) — either system-wide or in
  the project's `.dotnet/`
- NuGet access on the first build (Avalonia and Newtonsoft.Json)
- `pw-play`, `paplay` or `ffplay` for audio
- `gcc` only if you want to build the mock race

## Setup

Wheelgun compiles CrewChief's own telemetry sources for Linux instead of reimplementing
them, so the upstream checkout is needed next to this one:

```bash
git clone https://github.com/TommyLuco/WheelGun.git
cd Wheelgun
git clone https://gitlab.com/mr_belowski/CrewChiefV4.git upstream
git -C upstream checkout 3bcdc52   # the revision this port builds against
```

Upstream carries CrewChief's ~2 GB English voice pack under `upstream/CrewChiefV4/sounds`,
so expect a large clone. The pack can be skipped, but then the first start has nothing to
play until a pack is downloaded from the app.

If there is no system .NET 8 SDK, install one into the checkout:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir "$PWD/.dotnet"
```

`crewchief-linux` and `crewchief-gui` look in `.dotnet/` first, so no `PATH` changes are
needed.

## Run

```bash
./crewchief-gui                  # desktop app; press Start to listen on UDP 5606
./crewchief-gui --auto-start     # listen immediately
./crewchief-gui --lmu            # Le Mans Ultimate (shared memory, no UDP)
./crewchief-linux                # headless CLI, prints decoded frames
```

In Automobilista 2 / Project CARS 2: **Options → System → UDP Frequency 1**, UDP Protocol
Version **Project CARS 2**. The games may run under Proton; they send to localhost like
any other application.

Start and Stop control Wheelgun itself, never the game: the sim is launched separately, as
on Windows.

## Install

```bash
./install.sh                 # ~/.local: app, icons, menu entry, `wheelgun` command
./install.sh --prefix ~/apps # elsewhere; the binary lands in <prefix>/bin
./install.sh --uninstall     # removes the app, icons, entry and launcher
```

The installer publishes a self-contained `linux-x64` build to
`~/.local/share/wheelgun`, links `~/.local/bin/wheelgun`, adds *Wheelgun* under Games and
installs the hicolor icons. Settings and voice packs stay in `~/.config/crewchief-linux`
and survive install and uninstall. **Re-run the installer after pulling or building** — the
installed copy is a separate build from the checkout.

## Command line

`./crewchief-linux` is the headless side of the port; the window uses the same code.

| Command | What it does |
| --- | --- |
| `--help` | List every option |
| `--port 5606 --duration 10` | Decode UDP telemetry for a fixed time and print frames |
| `--packs` | Report sound pack, driver name and personalisation versions |
| `--download-pack drivers` | Download and install the newest driver-name update |
| `--install-pack personalisations pack.zip 148` | Install a pack from a file |
| `--languages` / `--install-language pack.zip` | List catalogues / install a language pack |
| `--lmu-selftest [--keep]` | Write LMU's buffers, decode them, report PASS |
| `--lmu-doctor` | Check the LMU install, Proton prefix, plugins and `/dev/shm` exports |
| `--lmu-dump` | Decode the live LMU buffers once, with the call the engineer would make |
| `--lmu-setup` / `--install-lmu-plugin [--wait]` | Set up LMU telemetry (closes LMU first) |
| `--engineer-test` | Replay a synthetic race through every rule; fails on a missing clip |
| `--audio-test` | Play a radio check and a spotter clip, exercise the queue |
| `--sizes` | Print the marshalled struct layouts against the wire format |

## Le Mans Ultimate

LMU publishes telemetry only through the rFactor 2 shared-memory plugin, and under Proton
Wine hides those named mappings inside the prefix. Wheelgun reads the exported `/dev/shm`
buffers, and can install the Wine build of the plugin for you:

1. **Downloads → Install LMU telemetry plugin (Proton)**, or
   `./crewchief-linux --install-lmu-plugin` — close LMU first.
2. In LMU, enable **Settings → Gameplay → Extra → Enable plugins**, then restart the game.
3. Select *Le Mans Ultimate* in Wheelgun (or pass `--lmu`) and press Start.

If the buffers are missing while LMU is running, Wheelgun offers **Close LMU and set it
up** instead of failing silently. `--lmu-doctor` explains exactly what is missing.

## Layout

```
crewchief-gui        launcher for the Avalonia window (builds on first run)
crewchief-linux      launcher for the headless CLI (builds on first run)
install.sh           user-level install: build, icons, desktop entry, launcher
packaging/           wheelgun.desktop template
assets/              icon master, rendered sizes, window screenshot
linux/
  Port/              Linux implementations: audio, spotter, engineer, LMU session, packs
  Compat/            WinForms/UserSettings/Utilities replacements
  mock/              single-file C mock race (AMS2/CARS2 UDP, no game needed)
  gui/               Avalonia frontend
  LinuxProgram.cs    CLI entry point
  PORTING.md         porting notes, upstream patches and verification log
upstream/            CrewChiefV4 checkout (not tracked; see Setup)
.dotnet/             project-local .NET SDK (not tracked)
```

## Development

There is no game on the build machine, so the UDP path has a mock: a scripted AMS2 race
with 12 cars, ten laps, a fuel burn and a yellow flag.

```bash
make -C linux/mock
./linux/mock/wheelgun-mock          # 20 Hz until Ctrl-C, UDP 5606
./crewchief-gui --auto-start        # in another terminal
```

Other headless checks:

```bash
./crewchief-gui --screenshot shot.png   # render the window off-screen to PNG
./crewchief-linux --engineer-test       # every engineer rule, no game or audio device
./crewchief-linux --audio-test          # audio queue, start/stop and urgent spotter clips
./crewchief-linux --lmu-selftest        # LMU buffers round-trip through the real reader
```

## Credits

Wheelgun is a port of **[CrewChiefV4](https://gitlab.com/mr_belowski/CrewChiefV4)** by
Britton IT Ltd, released under the MIT licence. The telemetry readers, protocol structs,
sound packs and voice clips are CrewChief's; this repository adds the Linux build, the
platform replacements and the Avalonia window. Many thanks to its author and to the
community that records and maintains the voice packs.

Wheelgun is not affiliated with CrewChief, or with any of the simulators it supports.
Automobilista 2, Project CARS 2 and Le Mans Ultimate are trademarks of their respective
owners.

## Licence

MIT — see [LICENSE](LICENSE).
