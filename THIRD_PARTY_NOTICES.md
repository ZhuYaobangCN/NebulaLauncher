# Third-party notices

This file covers third-party dependencies and resources only. Nebula Launcher's own source code, project-created icons and the procedurally generated default nebula wallpaper are licensed under the [MIT License](LICENSE). Third-party components and Unicode data retain their separate terms; the project's MIT License does not grant rights to those third-party materials.

## Runtime dependencies

| Component | Version | License / attribution | Included text |
| --- | --- | --- | --- |
| CommunityToolkit.Mvvm | 8.4.2 | MIT; .NET Foundation and Contributors | [License](licenses/CommunityToolkit.Mvvm-LICENSE.md), [package third-party notices](licenses/CommunityToolkit.Mvvm-NOTICES.txt) |
| MoonSharp | 2.0.0 | BSD 3-clause text; Copyright 2014–2016 Marco Mastropaolo, with additional upstream attributions | [License and attributions](licenses/MoonSharp-LICENSE.txt) |
| Microsoft.Data.Sqlite / Microsoft.Data.Sqlite.Core | 10.0.9 | MIT; Microsoft Corporation; .NET Foundation and Contributors | [License](licenses/Microsoft.Data.Sqlite-LICENSE.txt) |
| SQLitePCLRaw.bundle_e_sqlite3 / core / provider.e_sqlite3 / lib.e_sqlite3 | 2.1.13 | Apache-2.0; Copyright 2014–2024 SourceGear, LLC (package metadata) | [Apache license](licenses/SQLitePCLRaw-LICENSE.txt), [upstream notices](licenses/SQLitePCLRaw-NOTICES.txt) |
| SQLite native code contained in lib.e_sqlite3 | Native version checked by regression tests | Public-domain dedication by the SQLite authors | [SQLite copyright statement](https://www.sqlite.org/copyright.html); dedication also retained in the SQLitePCLRaw notices |
| .NET AppHost (Microsoft.NETCore.App.Host.win-x64) | 10.0.14 | MIT; .NET Foundation and Contributors | [License](licenses/AppHost-10.0.14-LICENSE.txt), [supplemental package notices](licenses/AppHost-10.0.14-NOTICES.txt) |
| Historical Microsoft.NETCore.App.Runtime.win-x64 | 10.0.13, older self-contained candidates only | MIT; .NET Foundation and Contributors | [License](licenses/NETCore-10.0.13-LICENSE.txt), [supplemental runtime pack notices](licenses/NETCore-10.0.13-NOTICES.txt) |
| Microsoft.WindowsDesktop.App.Runtime.win-x64 (WPF and WinForms) | 10.0.13, older self-contained candidates only; current installers use a shared runtime | MIT; .NET Foundation and Contributors, with component-specific third-party terms | [License](licenses/WindowsDesktop-10.0.13-LICENSE.txt), [WPF notices](licenses/WPF-10.0.13-NOTICES.txt), [WinForms notices](licenses/WinForms-10.0.13-NOTICES.txt) |

License texts are copied without translation. Toolkit texts come from the locked NuGet package. Microsoft.Data.Sqlite's text comes from [EF Core v10.0.9](https://github.com/dotnet/efcore/blob/v10.0.9/LICENSE.txt). SQLitePCLRaw's Apache text and notices are retained byte-for-byte from upstream commit [`0873d14f6dcb3a8537444679468499ab9f5a782a`](https://github.com/ericsink/SQLitePCL.raw/commit/0873d14f6dcb3a8537444679468499ab9f5a782a), whose [version stamp](https://github.com/ericsink/SQLitePCL.raw/blob/0873d14f6dcb3a8537444679468499ab9f5a782a/version_stamp/version_stamp.cs) declares 2.1.13. The 2.1.13 NuGet packages declare Apache-2.0 but contain neither these files nor a repository commit; this identifies the attribution source, not a proof of reproducible binary provenance. Upstream notices may describe components used by the wider upstream project; retaining them does not mean every component is included in this application.

The current AppHost license and supplemental notices are copied unchanged from the signed official [Microsoft.NETCore.App.Host.win-x64 10.0.14 package](https://www.nuget.org/packages/Microsoft.NETCore.App.Host.win-x64/10.0.14), whose metadata identifies dotnet/dotnet commit `0427b9abbead3fa64c6655eb4290c537397131fa`. These two texts are byte-identical to the retained 10.0.13 runtime-pack texts; their versioned filenames identify the exact package checked for this build.

The historical .NET Core license and notices and the Windows Desktop license are copied unchanged from the respective 10.0.13 NuGet runtime packs. Both packs identify the dotnet/dotnet source commit `4099f83977f4d29604a9aeb971fb0a7bc1d5f699`. The Windows Desktop pack has no aggregate third-party notice file; the [WPF text](https://github.com/dotnet/dotnet/blob/4099f83977f4d29604a9aeb971fb0a7bc1d5f699/src/wpf/THIRD-PARTY-NOTICES.TXT) and [WinForms text](https://github.com/dotnet/dotnet/blob/4099f83977f4d29604a9aeb971fb0a7bc1d5f699/src/winforms/THIRD-PARTY-NOTICES.TXT) are retained from that exact commit. Notices may describe the wider upstream project rather than only the files in this candidate. Older candidates retain their original runtime texts and manifests and are not relabeled as the current runtime version.

These texts remain alongside normal build and publish outputs for AppHost attribution and supplemental historical documentation. Current Release outputs are framework-dependent: neither the application nor the single-file maintenance helper bundles the shared .NET runtime. Setup checks for the required x64 .NET 10 Desktop Runtime and, when missing, downloads the separately signed Microsoft installer using pinned hashes. The local manifest records this prerequisite and the published file hashes. The [dependency inventory](docs/DEPENDENCIES.md) also records development-only packages. Retaining the older framework notices does not mean those framework binaries are included in the current installer.

MoonSharp's license and additional attributions are retained byte-for-byte from the official [v2.0.0.0 tag](https://github.com/moonsharp-devs/moonsharp/blob/v2.0.0.0/LICENSE). NuGet normalizes that package version to 2.0.0; its older metadata provides a license URL rather than an embedded license or SPDX expression. Only the managed interpreter is used for the built-in Lua widgets. The retained upstream text also mentions debugger code and artwork; those debugger tools and icons are not included in the application.

## Installer tooling and generated installer code

The Windows installer is built with **Inno Setup 7.1.0**, by Jordan Russell and Martijn Laan. Its compiler is a build tool; generated setup and uninstall executables include upstream installer code. The exact [is-7_1_0 license](https://github.com/jrsoftware/issrc/blob/is-7_1_0/license.txt) is retained unchanged in [InnoSetup-7.1.0-LICENSE.txt](licenses/InnoSetup-7.1.0-LICENSE.txt). See the [official project](https://jrsoftware.org/isinfo.php) for distribution conditions. This is the upstream Inno Setup License, not MIT and not Nebula Launcher's source license.

The verified official compiler's Authenticode signer is Pyrsys B.V.; the retained license identifies Jordan Russell and Martijn Laan as copyright holders. Compiler identity, version and hashes are recorded in the local installer manifest. The compiler itself is not installed with Nebula Launcher. The maintenance helper uses the shared runtime described above; its single-file publishing graph is separate from the application's multi-file publishing graph.

## Artwork and references

- `src/NebulaLauncher.App/Assets/nebula-icon.xaml`, its generated multi-size `nebula.ico`, `src/NebulaLauncher.App/Assets/nebula-wallpaper.png` (generated deterministically by `scripts/generate-default-wallpaper.ps1`), the README's `docs/assets/nebula-mark.svg` adaptation and the installer artwork generated by `scripts/generate-installer-art.ps1` are project-created artwork, licensed under the project's [MIT License](LICENSE).
- Users may still choose any local PNG, JPG or BMP image as a personal custom wallpaper in **Settings → Appearance & Layout**; personal custom wallpapers stay local in `%LOCALAPPDATA%\NebulaLauncher\` and are never bundled into releases. The `README.md` preview screenshots (`docs/assets/preview-*.jpg`) illustrate real desktop usage with a personal custom wallpaper and locally installed third-party application icons; those third-party artworks and icons are not distributed inside Nebula Launcher binaries or covered by the MIT License.
- The temporary lock warning is drawn in code and inspired by EVA interfaces. No animation screenshot, font, video or reference-site image is packaged. This description is not a grant of rights to third-party artwork or brands.

## Unicode Unihan data

Search/pinyin-initials.txt is derived from Unicode 17.0.0 Unihan kMandarin and kHanyuPinyin.
Source: https://www.unicode.org/Public/17.0.0/ucd/Unihan.zip
Generated using scripts/generate-pinyin.ps1. This notice applies to the Unicode data only, not the project's own source code.

UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
