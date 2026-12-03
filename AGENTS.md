# Notes for coding assistants

This project is a plugin for [Meerkat](https://github.com/dominique-boerner/meerkat) on Linux. Meerkat
loads the assembly from its plugins folder; every public class in it that implements `IOverlayWidget`
becomes a widget. The contracts come from the source tree of Meerkat named by `MeerkatSource`; for now
that is the branch `pr/10-machine-menu-entries-v2` of https://github.com/nschmidt34/meerkat (draft pull
requests #50 and #60 of the upstream repository, not merged). Read its types instead of guessing them,
and `docs/building-widgets.md` there for how they are meant to be used. See [README.md](README.md) for
building and installing, and for the interface of the print program.

## Commands

- `dotnet test Meerkat.Plugins.BambuPrinter.slnx -c Release` runs the tests. They need no display; the
  only broker and camera are in the test process, on the loopback address, and the only programs run are
  small shell scripts of the tests.
- `dotnet build Meerkat.Plugins.BambuPrinter/Meerkat.Plugins.BambuPrinter.csproj -c Release -t:InstallPlugin`
  installs the plugin for the user. Do not run it, and do not end Meerkat, without being asked.

## Rules

- The widget sends no command that starts a print itself. A print is started only by the program the
  user configured, after the confirmation. Nothing that moves, heats or stops the printer is sent without
  the confirmation it asks for today. Never send anything to a real printer, and never run a real print
  program, while developing.
- The access code goes into `IWidgetSecretStore`, never into the settings, a log or an error message.
- A certificate that is not the confirmed one is not connected to.
- Do not change the id of the widget (`printer`), its settings or the key of the access code.
- Meerkat creates the widget with the services of its shell: keep one public constructor that asks for
  those only.
- Meerkat brings the contracts, Avalonia and the toolkit; they are built against, not copied. Keep the
  output to what the plugin alone needs, and keep it the same for the same sources: users approve exactly
  these files. Never write into the folder of the plugin.
