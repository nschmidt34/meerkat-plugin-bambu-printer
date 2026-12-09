# Notes for coding assistants

This project is a plugin for [Meerkat](https://github.com/dominique-boerner/meerkat) 2.x. Its tests run on
Linux and Windows, and Meerkat has loaded it on both (on Windows only up to its tab, no printer reached): claim
no more than that without having run it there. Meerkat loads the assembly from its plugins
folder; every public class in it that implements `IOverlayWidget` becomes a widget. The contracts come as
the packages `DominiqueBoerner.Meerkat.*` from nuget.org, or from the source tree named by `MeerkatSource`;
read their types instead of guessing them, and `docs/building-widgets.md` of Meerkat for how they are meant
to be used. See [README.md](README.md) for building and installing. For the interface of the print program,
see there too. `Meerkat.Plugins.BambuPrinter/Meerkat.Plugins.BambuPrinter.xml` is what the plugin says about
itself and its entry in the registry of Meerkat: keep it true. `Version` in the project is what a release
tag `v…` has to name, see `.github/workflows/release.yml`.

The code is the same for both systems: no `#if`, and `OperatingSystem.IsWindows()` at run time only where the
systems differ. A test that starts a program starts `tests/Meerkat.Plugins.BambuPrinter.TestTool`, not `sh` or
another program that only one system has, so that every test runs on both.

## Commands

- `dotnet test Meerkat.Plugins.BambuPrinter.slnx -c Release` runs the tests. They need no display; the
  only broker and camera are in the test process, on the loopback address, and the only program run is the
  stand-in `TestTool`.
- `dotnet build Meerkat.Plugins.BambuPrinter/Meerkat.Plugins.BambuPrinter.csproj -c Release -t:InstallPlugin`
  installs the plugin for the user (`%LocalAppData%\Meerkat\plugins` on Windows). Do not run it, and do not end Meerkat, without being asked.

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
  output to what the plugin alone needs, and keep it the same for the same sources. Never write into the folder
  of the plugin.
