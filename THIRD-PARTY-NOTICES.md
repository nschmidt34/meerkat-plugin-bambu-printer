# Third-party notices

## Meerkat

Parts of this repository are derived from Meerkat, <https://github.com/dominique-boerner/meerkat>, and its
Linux draft:

- `.github/workflows/release.yml`: the release workflow of Meerkat's plugin template, with the path of the
  project changed
- `.editorconfig`: Meerkat's, with the line ending changed
- `Directory.Build.props`: in part
- `Meerkat.Plugins.BambuPrinter/Meerkat.Plugins.BambuPrinter.csproj`: follows Meerkat's plugin template
- `Meerkat.Plugins.BambuPrinter/PrinterWidget.cs`, `Settings/` and `ViewModels/`: follow the structure of
  Meerkat's widgets and sample plugin
- `Meerkat.Plugins.BambuPrinter/Views/*.axaml`: layout and styling adapted from the views of Meerkat's
  built-in widgets
- `tests/Meerkat.Plugins.BambuPrinter.Tests/Headless.cs`, `Fakes.cs` and the test project file: adapted
  from Meerkat's Linux tests

Meerkat is under the MIT License:

```
MIT License

Copyright (c) 2026 Meerkat contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## NuGet packages

Referenced by the project files; none of their code is in this repository. Installing the plugin copies
`MQTTnet.dll` into the plugin folder.

| Package | Version | License | Copyright holder |
|---|---|---|---|
| DominiqueBoerner.Meerkat.Abstractions | 2.0.0 | MIT | Meerkat contributors |
| Avalonia, Avalonia.Headless, Avalonia.Skia | 12.2.1 | MIT | The AvaloniaUI Project |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | .NET Foundation and Contributors |
| MQTTnet, MQTTnet.Server | 5.2.0.1603 | MIT | .NET Foundation and Contributors |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | MIT | Microsoft |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | Microsoft |
| xunit | 2.9.3 | Apache-2.0 | .NET Foundation |
| xunit.runner.visualstudio | 4.0.1 | Apache-2.0 | .NET Foundation |

Avalonia.Headless, Avalonia.Skia, MQTTnet.Server, Microsoft.Extensions.DependencyInjection,
Microsoft.NET.Test.Sdk and the xunit packages are used by the tests only.

## MQTTnet

The zip of a release carries `MQTTnet.dll` unchanged. MQTTnet is Copyright (c) .NET Foundation and Contributors and
under the MIT License: the permission notice and disclaimer are word for word those printed under *Meerkat* above.

## Names

This project is not affiliated with, endorsed or supported by Bambu Lab or the Meerkat project. "Bambu Lab"
and the names of its products are trademarks of their owner and are used only to say what the plugin works
with.
