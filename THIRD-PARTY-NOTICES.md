# Third-party notices

AgentBoard uses the open-source packages below. Licence identifiers and URLs are taken from each
package's `.nuspec` (the repository URL, or the project URL when the package names no repository).
Each licence's full text ships inside its NuGet package and is at the URL given.

The app's icons (the line icons in `src/AgentBoard.App/Styles/Icons.axaml` and `Assets/app.ico`)
were drawn for this project and are covered by this repository's own licence.

The release build is self-contained (`win-x64`, a single `AgentBoard.exe`; see the README): it includes the .NET 10
runtime, Microsoft.NETCore.App 10.0.x, under the MIT licence (https://github.com/dotnet/runtime). The runtime carries
third-party code of its own; its notices are in
https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT.

## Shipped with the app

The .NET runtime, and the packages whose assemblies or native libraries end up in the published app (inside
`AgentBoard.exe`).

| Package | Version | Licence | Source |
|---|---|---|---|
| .NET runtime (Microsoft.NETCore.App, win-x64) | 10.0.x | MIT (its third-party notices: https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) | https://github.com/dotnet/runtime |
| Avalonia | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Desktop | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Themes.Fluent | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.FreeDesktop | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.FreeDesktop.AtSpi | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.HarfBuzz | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Native | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Remote.Protocol | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Skia | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Win32 | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.X11 | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia/ |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause (LICENSE file in the package) | https://github.com/AvaloniaUI/angle/ |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | https://github.com/CommunityToolkit/dotnet |
| HarfBuzzSharp | 8.3.1.3 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| HarfBuzzSharp.NativeAssets.Win32 | 8.3.1.3 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| HarfBuzzSharp.NativeAssets.Linux | 8.3.1.3 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| HarfBuzzSharp.NativeAssets.macOS | 8.3.1.3 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| MicroCom.Runtime | 0.11.6 | MIT | https://github.com/kekekeks/MicroCom |
| Microsoft.Data.Sqlite | 10.0.15 | MIT | https://github.com/dotnet/dotnet |
| Microsoft.Data.Sqlite.Core | 10.0.15 | MIT | https://github.com/dotnet/dotnet |
| SkiaSharp | 3.119.4 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| SkiaSharp.NativeAssets.Win32 | 3.119.4 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| SkiaSharp.NativeAssets.Linux | 3.119.4 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| SkiaSharp.NativeAssets.macOS | 3.119.4 | MIT | https://go.microsoft.com/fwlink/?linkid=868515 |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.13 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.13 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| Tmds.DBus.Protocol | 0.94.1 | MIT | https://github.com/tmds/Tmds.DBus.git |

### Native libraries in the published app

- `av_libglesv2.dll` (ANGLE, from Avalonia.Angle.Windows.Natives): BSD-3-Clause, copyright The ANGLE Project Authors.
- `libSkiaSharp` (Skia) and `libHarfBuzzSharp` (HarfBuzz), from the SkiaSharp and HarfBuzzSharp native-asset
  packages: these include third-party code (Skia, HarfBuzz, FreeType, libpng, zlib, libjpeg-turbo, libwebp, expat,
  ICU and others) under their own licences, listed in full in `THIRD-PARTY-NOTICES.txt` inside those packages.
- `e_sqlite3` (SQLite, from SQLitePCLRaw.lib.e_sqlite3): SQLite itself is in the public domain.
- `libAvaloniaNative.dylib` (from Avalonia.Native, macOS only): MIT; not in the `win-x64` release.

The `win-x64` release holds only the Windows x64 native libraries. A build without a runtime identifier (`dotnet build`)
also copies the other platforms' native folders; they are not used on Windows.

### Restored but not shipped

Avalonia.BuildServices 11.3.2 (MIT, https://github.com/AvaloniaUI/Avalonia.BuildServices), used during the build,
and SkiaSharp.NativeAssets.WebAssembly 3.119.4 / HarfBuzzSharp.NativeAssets.WebAssembly 8.3.1.3 (MIT,
https://go.microsoft.com/fwlink/?linkid=868515): restored as dependencies, nothing from them is copied to the
published app. Neither are the `.pdb` symbol files some of the packages carry.

## Test project only

Used by `tests/AgentBoard.Tests`; none of these ship with the app.

| Package | Version | Licence | Source |
|---|---|---|---|
| xunit (with xunit.core, xunit.assert, xunit.extensibility.core, xunit.extensibility.execution) | 2.9.3 | Apache-2.0 | https://github.com/xunit/xunit |
| xunit.abstractions | 2.0.3 | Apache-2.0 (licence URL in the nuspec) | https://github.com/xunit/xunit |
| xunit.analyzers | 1.18.0 | Apache-2.0 | https://github.com/xunit/xunit.analyzers |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |
| Microsoft.NET.Test.Sdk (with Microsoft.TestPlatform.ObjectModel, Microsoft.TestPlatform.TestHost, Microsoft.CodeCoverage) | 17.14.1 | MIT | https://github.com/microsoft/vstest |
| coverlet.collector | 6.0.4 | MIT | https://github.com/coverlet-coverage/coverlet.git |
| Newtonsoft.Json | 13.0.3 | MIT | https://github.com/JamesNK/Newtonsoft.Json |
