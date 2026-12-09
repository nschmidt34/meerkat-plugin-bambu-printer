# Meerkat.Plugins.BambuPrinter

The widget "3D-Printer" for [Meerkat](https://github.com/dominique-boerner/meerkat), loaded as a plugin.
It watches a Bambu Lab printer in LAN mode, such as a P1S, over MQTT with TLS.

- State and progress in the status bar; a tab with temperatures, fans, filament, errors, the chamber
  camera and a read-only terminal.
- It can pause, resume and stop a print, set speed, fans and the chamber light, preheat and home. The
  controls need Developer Mode on the printer.
- It can start a sliced `.3mf` file, but only **through a program of your own** that you name in the
  settings, and only after you agreed to it. Without such a program it cannot start a print. See
  [Starting a print](#starting-a-print).
- The certificate of the printer is pinned after you confirmed it, and the access code is kept in the
  keyring.

This project is not affiliated with, endorsed or supported by Bambu Lab. "Bambu Lab" and the model names
only say what it is meant to work with. It uses the interfaces the printer offers on the local network,
which a firmware update may change.

## What it can change

**On the printer** (the controls need Developer Mode):

| Control | Asks first? |
|---|---|
| Pause, Resume | yes |
| Stop: the print cannot be resumed | yes |
| Speed: silent, standard, sport, ludicrous | only while there is a job |
| Part, auxiliary and chamber fan: 0, 25, 50, 75, 100 % | only while there is a job |
| Chamber light on, off | no |
| Preheat nozzle/bed: PLA 225/70, PETG 255/70, ABS 260/90 (°C); stays hot until switched off | yes |
| Heaters off | no |
| Home the axes: print head and bed move to their end positions | yes |
| Start a print, through your program | yes |

Preheating, switching the heaters off and homing are offered only while there is no job. The preheat
values are fixed in the code; check that they suit your filament and build plate. The widget also asks
the printer for its full status: when it connects, when you press *Refresh status*, after a start program
ended well, and by itself (at most every five minutes) if nothing was heard for a minute while the page
is open or a start is watched.

**On the network**: while Meerkat is shown and the widget is on, it keeps one connection to port 8883
of the printer, also with the panel closed. While the camera line is open and visible, it also reads
port 6000. *Connect* in the settings reads the printer's certificate.

**On this computer**: it stores the settings below in the settings file of Meerkat and the access code in
the keyring (*Remove printer* deletes both). It runs your print program **with all your rights**, and ends
it, with what it started, when it takes too long. *Copy* in the terminal puts the terminal's lines on
the clipboard.

**Risks**:

- The controls act on a machine that gets hot and moves. Homing with a part on the bed can damage the
  part and the printer, a heater left on stays on, a stopped or disturbed print is lost.
- The widget sees only what the printer reports. It cannot see whether the build plate is clear or what
  is in the way; check before you agree.
- Developer Mode lets programs on your network that know the access code control the printer. Understand
  that before you switch it on.
- The certificate is trusted the first time because you say so. Nothing proves that the address is your
  printer.

## Requirements

- **Meerkat 2.0.0 or later** (widget contracts 2.x); an earlier Meerkat does not load this plugin. The downloads of
  Meerkat are for Windows; on Linux it is built from source, see [Install](#install).
- **Linux and Windows, from the same code.** MQTT with TLS and the camera are plain .NET; the file dialog, the
  clipboard and the secret store come from Avalonia and Meerkat. Where the two systems differ, the text says so:
  the folder of the plugins, and what counts as a print program (on Windows an `.exe` or `.com` file, see
  [Starting a print](#starting-a-print)). The automated tests run on both. The plugin was loaded by Meerkat on
  Linux only, never by Meerkat on Windows, so its entry in `Meerkat.Plugins.BambuPrinter.xml` still names Linux only.
- The .NET 10 SDK (building Meerkat itself asks for 10.0.404 or later) and `git`.
- On this computer: `secret-tool` (package `libsecret-tools` on Ubuntu) with a keyring that offers the
  Secret Service, a desktop that can show a file dialog, and what Meerkat itself needs. For starting
  prints, your print program and whatever it needs. The tests run a small program of their own
  (`tests/Meerkat.Plugins.BambuPrinter.TestTool`), the same on both systems.
- The printer: in LAN mode, reachable on ports 8883 and 6000; its address, serial number and access code
  (shown on its screen); Developer Mode for the controls.

Nothing has to be installed on other machines for the plugin itself.

## Build

The contracts of Meerkat come as packages from nuget.org, so this repository is all it takes:

```sh
git clone https://github.com/nschmidt34/meerkat-plugin-bambu-printer.git
cd meerkat-plugin-bambu-printer
dotnet test Meerkat.Plugins.BambuPrinter.slnx -c Release
```

To build against a source tree of Meerkat instead, give `-p:MeerkatSource=/full/path/to/meerkat`, or put a file
`Local.props` next to this README (kept out of git):

```xml
<Project>
  <PropertyGroup>
    <MeerkatSource>/full/path/to/meerkat</MeerkatSource>
  </PropertyGroup>
</Project>
```

## Install

Meerkat itself, if you do not run it yet (the SDK it asks for is 10.0.404 or later):

```sh
git clone --branch v2.0.0 https://github.com/dominique-boerner/meerkat.git
dotnet publish meerkat/src/Meerkat.App -c Release -o ~/meerkat-app
~/meerkat-app/Meerkat
```

Then quit Meerkat (its tray menu, or `~/meerkat-app/Meerkat quit`), install the plugin from the folder of this
repository, and start Meerkat again:

```sh
dotnet build Meerkat.Plugins.BambuPrinter/Meerkat.Plugins.BambuPrinter.csproj -c Release -t:InstallPlugin
```

This replaces the folder `~/.local/share/Meerkat/plugins/Meerkat.Plugins.BambuPrinter` (below
`$XDG_DATA_HOME` where that is set, or in `-p:PluginsDirectory=…`) with the plugin's assembly and
`MQTTnet.dll`. On Windows the folder is `%LocalAppData%\Meerkat\plugins\Meerkat.Plugins.BambuPrinter`.

**No approval step.** Meerkat loads plugins from that folder **without asking**. The *Plugins* page of the
settings lists the plugins that were found, says why one does not work, and can switch one off or remove it.

Plugins run inside Meerkat with all your rights, and the secret store does not separate plugins from each
other. Install only what you trust.

**KDE on Wayland:** with Meerkat 2.0.0 the file dialog of *Choose file …* may open behind the panel (see
[pull request #55](https://github.com/dominique-boerner/meerkat/pull/55)).

## Using it

On the settings page of the widget enter address, serial number and access code, press *Connect*, look
at the fingerprint of the certificate and, if you trust it, press *Trust and connect*. Nothing is stored
and the access code is not sent before that. Another certificate than the confirmed one is refused until
you confirm it there. A refused access code is not tried again by itself.

## Settings

The widget has the id `printer`. Stored in the settings file of Meerkat under `WidgetSettings.printer`:
`Address`, `Serial`, `CertificateSha256`, `PrintProgram`, `PrintStartArgument`,
`PrintsFromExternalSpool`. The access code is in the keyring under the key
`printer/access-code/<serial number>`.

## Camera

While the printer is connected, the page has a line *Camera*; open it to see the picture of the chamber
camera. It is read only while it is open and the page can be seen. Expect about one picture a second or
fewer. It is read over TLS from port 6000 of the printer with the access code, which is sent only if the
printer shows the certificate you confirmed. Nothing is stored. Folding the line, closing the panel or
changing the tab ends the connection. This is the camera interface of P1 and A1 printers; only a P1S was
tried.

## Starting a print

The widget does not upload files or send a start command itself. It calls a program that does, which
you name on its page of the settings together with the argument that makes it start. No such program
comes with this repository.

On the page of the widget:

1. *Choose file …* shows print time, filament weight and material as the file says them. Nothing is run.
2. *Prepare* runs the program without the argument.
3. *Print …* asks, with what the file says and what should be known; *Start print* runs the program with
   the argument. If the file changed since it was prepared, nothing is started.
4. The widget watches the printer, also while the panel is closed. The status bar says *starting*, then
   *preparing*, then the progress.

A start counts as successful only once the printer prints a layer of the job; "running" also covers
heating and loading, which can still fail. It is reported as **failed** (a red entry and a card) if the
program ends with another code than 0 before the printer shows a job, if the program ends well and no
job appears within 2 minutes, or if the job fails or ends before its first layer. It is reported as
**not confirmed** if no layer was seen after 30 minutes, if the printer cannot be seen by then, or if
another printer is entered meanwhile.

### The print program: its interface

The program is run in exactly two ways:

| Call | What the program has to do | Exit code |
|---|---|---|
| `PROGRAM FILE` | Prepare and tell about the file, if you like. **Start nothing.** | 0 if a start can follow |
| `PROGRAM FILE ARGUMENT` | Upload the file and start the print. | 0 only if the print was started |

**A program that prints when it is given the file alone prints without any confirmation.** Make it
refuse everything it does not expect.

*How it is run*

- `PROGRAM` is the setting *Program that starts prints*: a full path, or one beginning with `~/` (on
  Windows also `~\`), of an executable file. It is run directly, without a shell. On Linux a script needs its
  `#!` line. On Windows it has to be an `.exe` or `.com` file, whose ending may be left out; a script such as
  `.cmd`, `.bat` or `.ps1` is not taken, as `cmd.exe` would read its arguments once more, which is a shell.
- `FILE` is the full path of a sliced `.3mf` file that holds `Metadata/plate_1.gcode` and is at most 1 GB. The file *name*
  holds no quotes, backslash, backtick, `$` or control characters; such files are refused. The folders in
  the path are not checked and may hold blanks or anything else, so quote it.
- `ARGUMENT` is the setting *Argument that starts the print*, for example `--start`. The whole text,
  without blanks at its ends, is **one** argument; it is not split at blanks. The widget gives no other
  options or environment variables.
- The working folder is your home folder. The environment is that of Meerkat, with the folder of the
  program added to the end of `PATH`, so that a script finds helpers that lie next to it. A desktop
  session's `PATH` may lack what your shell adds.
- Its input is closed at once and there is no terminal: it cannot ask for anything, a password included.
- It is told **neither the printer nor the access code**, and no plate number or spool. It has to find
  these itself, print **on the printer the widget watches** (that is where the widget looks for the job),
  and print the first plate, whose time and weight were shown.

*What it says*

- Nothing it writes is parsed: only the exit code counts.
- Standard output and standard error are read as UTF-8, line by line, and shown on the page (the last 30
  lines, up to 200 characters each) and in the terminal. Terminal colour codes are removed, empty lines
  left out. Flush your output if it should appear while the program runs; the order between the two
  streams is not kept strictly.
- Only the access code of the printer is blanked out. **Print no other secrets.**
- Output written by a background process more than 2 seconds after the program ended is not shown.

*How long it may take*

- Preparing: 6 minutes. Then, or on *Stop preparing*, or when the widget is switched off, the program and
  what it started are killed, without a chance to clean up.
- Starting: a start that was agreed to cannot be cancelled from the widget. A program that still runs
  after about 30 minutes is killed in the same way. Quitting Meerkat while it uploads may cut it off.
- After a start program ended with 0, the printer has 2 minutes to show a job.

*A skeleton* that does nothing but follow the rules (it prints nothing; fill in your own upload and
start):

```sh
#!/bin/sh
# print-file FILE            prepare: check, start nothing
# print-file FILE --start    upload FILE and start it
case $# in
    1) echo "Would print $(basename -- "$1"). Nothing was started." ; exit 0 ;;
    2) [ "$2" = "--start" ] || { echo "unknown argument" >&2; exit 2; } ;;
    *) echo "usage: print-file FILE [--start]" >&2; exit 2 ;;
esac
# Upload "$1" and start it here. End with 0 only if the printer accepted the start.
echo "starting is not written yet" >&2
exit 1
```

### The spool

The program is told nothing but the file, so it cannot be told which spool to use. The setting *The
program prints from the external spool, not from the AMS* says what your program does; set it to match.

### When no start is offered

- While the printer prints, prepares or is paused, while it is not connected, and while nothing was
  heard from it for 2 minutes.
- When the spool does not fit the program. Without the setting above, the widget takes the program to
  print **from the AMS** and offers no start when the printer feeds from the external spool, reports no
  AMS or an AMS without filament. With it, no start is offered while a slot of the AMS is loaded into the
  print head, or for a file of several filaments. Either way none is offered while the printer has not
  said where its filament comes from.

It only warns when no slot of the AMS holds the material of the file, when nothing is loaded into the
print head, when the file uses several filaments (the slots cannot be chosen) or holds several plates,
when the last print failed and when the printer reports errors.

While a start is under way, preheating, switching the heaters off and homing are not offered. Once the
printer shows the job, *Stop* ends it.

## What is tested and what is not

**Since the move to Meerkat 2.0.0** only this was done: the automated tests, against the packages of nuget.org
and against the source of Meerkat, and a trial on a virtual X server (Xvfb with openbox, not a real desktop):
the plugin, packed as a release packs it, was loaded by Meerkat built from the tag `v2.0.0` with an empty home
folder, was listed as active on the *Plugins* page and showed its tab. Nothing was set up there: no real
machine, printer or program was reached. The automated tests were also run on Windows (against the packages
and against the source of Meerkat), and the plugin, built from this source, was loaded by Meerkat 2.7.0 on Windows and showed its tab; no printer was set up or reached there. **Any real use
described below was before the move**, with a build against the draft pull requests that led to Meerkat's Linux
app.

- **Automated tests** use stand-ins: a made-up printer (fake connection, camera, print program, settings
  and keyring), an MQTT broker and a camera inside the test process on the loopback address with
  throw-away certificates, a small stand-in program for the program runner, made-up `.3mf` files, and Avalonia
  without a display. They reach no printer.
- **Real use**: on one computer with KDE Plasma on Wayland, with a private build of that draft with further
  changes, and a real Bambu Lab P1S: the status display and the camera picture worked, and one test print
  was started from Meerkat from the external spool, through a print program that is not part of this
  repository. Pause, Resume and Stop were confirmed at the printer.
- **Never tried on real hardware**: any other printer model; a print from the AMS; speed, fans, chamber
  light, preheating, heaters off and homing; the failure paths (changed certificate, refused access
  code, failed or unconfirmed starts); firmware versions other than the one on that printer.

## No warranty

This software comes without warranty of any kind. It controls a machine that gets hot and moves; you use
it at your own risk. See [LICENSE](LICENSE).

## License

MIT, see [LICENSE](LICENSE). Parts are derived from Meerkat, and MQTTnet, which is installed with the
plugin, is under its own MIT license; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
