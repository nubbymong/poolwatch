# Third-party notices

PoolWatch is MIT-licensed ([LICENSE](LICENSE)). Its releases (the installer and the two zip downloads) also contain the
third-party software below. Each item says what ships, where it comes from, and the licence it is distributed under.
PoolWatch does not ship, start or depend on Sysinternals tools (RAMMap, PoolMon): it only recognises a scheduled task of
yours that runs RAMMap. Work PoolWatch builds on without shipping it is credited under
[Credited, not shipped](#credited-not-shipped).

## What ships

| Component | Version | In the release as | Licence (as declared by the package) |
|---|---|---|---|
| Microsoft.Diagnostics.Tracing.TraceEvent ([PerfView](https://github.com/microsoft/perfview)) | 4.0.2 | `Microsoft.Diagnostics.Tracing.TraceEvent.dll`, `Microsoft.Diagnostics.FastSerialization.dll`, `Dia2Lib.dll`, `TraceReloggerLib.dll` (inside `app\PoolWatch.exe`, PoolWatch itself) | MIT, © Microsoft Corporation |
| TraceEvent's native DLLs | from TraceEvent 4.0.2 | `app\amd64\KernelTraceControl.dll` (Windows Performance Toolkit, 10.0.22000.1) and `app\amd64\msdia140.dll` (the Debug Interface Access SDK, 14.50.35403.0), next to PoolWatch itself; both Microsoft binaries, Authenticode-signed by Microsoft Corporation | Microsoft redistributable binaries. Microsoft ships them inside the TraceEvent NuGet package, which declares MIT (see below), and distributes them under Microsoft's own terms; they are not themselves open source. See the note below. |
| Microsoft.Diagnostics.NETCore.Client ([dotnet/diagnostics](https://github.com/dotnet/diagnostics)) | 0.2.661903 | inside `app\PoolWatch.exe` (a TraceEvent dependency) | MIT, © Microsoft Corporation |
| Microsoft.Extensions.Logging.Abstractions, Microsoft.Extensions.DependencyInjection.Abstractions ([dotnet/runtime](https://github.com/dotnet/runtime)) | 8.0.3 and 8.0.2 | inside `app\PoolWatch.exe` (Logging.Abstractions is a dependency of Microsoft.Diagnostics.NETCore.Client, and DependencyInjection.Abstractions one of Logging.Abstractions) | MIT, © .NET Foundation and Contributors |
| System.Management ([dotnet/runtime](https://github.com/dotnet/runtime)) | 10.0.15 | inside `app\PoolWatch.exe` | MIT, © .NET Foundation and Contributors |
| .NET runtime and Windows Desktop runtime (Microsoft.NETCore.App, Microsoft.WindowsDesktop.App) | the .NET 10 patch the release was built with | inside `app\PoolWatch.exe` of the self-contained download and of the installer, which installs that build | MIT, © .NET Foundation and Contributors; the runtime's own third-party notices are in [dotnet/runtime THIRD-PARTY-NOTICES.TXT](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) and [dotnet/winforms THIRD-PARTY-NOTICES.TXT](https://github.com/dotnet/winforms/blob/main/THIRD-PARTY-NOTICES.TXT). The self-contained download and the installer also carry the runtime packs' own files, in `licenses\Microsoft.NETCore.App\` (`LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`) and `licenses\Microsoft.WindowsDesktop.App\` (`LICENSE.TXT`, the pack's `LICENSE`; that pack carries no notices file) |
| The .NET runtime's native parts compiled into the launcher (NativeAOT: the Microsoft.DotNet.ILCompiler packages and their runtime pack) | the .NET 10 patch the release was built with | inside the launcher: the install folder's `PoolWatch.exe` (and the same file as `PoolWatch-selfcontained.exe` in both zips, and in an install where a zip's copy had that file) | MIT, © .NET Foundation and Contributors; the runtime's own third-party notices as in the row above. Both downloads and the installer carry the files of the NativeAOT compiler packages the launcher was built with, in `licenses\Microsoft.DotNet.ILCompiler\` (`LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`) |
| Microsoft Visual C++ runtime static libraries | from the Visual Studio C++ build tools CI links the launcher with | compiled into the launcher by its NativeAOT build (the .NET runtime's native libraries are built against the static Visual C++ runtime): code from those of `libcmt.lib`, `libvcruntime.lib`, `libcpmt.lib`, `libconcrt.lib` and `oldnames.lib` that the link uses, and GUID definitions from the Windows SDK's `uuid.lib` if it uses that. CI lists the libraries each build's link used, from the linker's map, and stops the build on any library this file does not cover. The Universal C Runtime is not compiled in: the launcher uses Windows' own (`ucrtbase.dll`, through the `api-ms-win-crt` DLLs), and imports no Visual C++ runtime DLL; CI stops the build if either changes | Microsoft's Visual Studio licence terms (Distributable Code), which come with those build tools and let a program built with them carry that code; the Windows SDK's licence terms for `uuid.lib`; not open source |
| [Inno Setup](https://jrsoftware.org/isinfo.php) | 6.7.3 | the installer's setup program and the uninstaller, `unins000.exe` | the Inno Setup License (below): permissive, any purpose including commercial, keeping its copyright notice; © Jordan Russell, portions © Martijn Laan |

The test projects use xUnit (Apache 2.0), the .NET test SDK (MIT), and FsCheck (BSD-3-Clause) with FSharp.Core (MIT)
for the property tests; they are not part of a release.

### Note on the native DLLs

`KernelTraceControl.dll` and `msdia140.dll` are the only non-managed, non-.NET-runtime binaries in a
framework-dependent release (the installer adds Inno Setup's `unins000.exe`; the launcher, the install folder's
`PoolWatch.exe`, is native code too, but it is PoolWatch's own code with the .NET runtime and the Visual C++ runtime code
compiled in, the rows above).
They are Microsoft components (Windows Performance Toolkit and the Debug Interface Access SDK), carried inside the
TraceEvent NuGet package by its publisher,
Microsoft. The package itself carries **no licence file and no third-party-notice file**; its `.nuspec` is the only
licence statement, and it declares:

```xml
<license type="expression">MIT</license>
<licenseUrl>https://licenses.nuget.org/MIT</licenseUrl>
<copyright>© Microsoft Corporation. All rights reserved.</copyright>
<projectUrl>https://github.com/Microsoft/perfview</projectUrl>
```

So the MIT expression is Microsoft's declared licence for the package as it distributes it. The two native DLLs are
Microsoft redistributable binaries, not open-source projects in their own right; this notice does not claim any licence
over them beyond Microsoft's redistribution of them inside this MIT-licensed package. PerfView's repository
(github.com/microsoft/perfview, `documentation`) is the upstream source for how these files are produced and shipped.

## Credited, not shipped

| Work | What PoolWatch takes from it | Licence |
|---|---|---|
| [bentoner/windows-token-leak](https://github.com/bentoner/windows-token-leak) | The documentation of the Windows 11 token leak: the builds it was seen on and how it happens. No code or text is copied. | MIT |
| [gunrgbcr/windows-token-leak-logon-fix](https://github.com/gunrgbcr/windows-token-leak-logon-fix) | The idea of the workaround (setting the live foreground lock timeout to 0 at logon) and of testing for the leak first. PoolWatch's token-leak guard is an independent re-implementation from the public description; no code or text is copied. | None declared: the repository has no licence file, none in its README and none in GitHub's licence field (checked 2026-10-28), so nothing from it is redistributed |
| [Faarfarin, openai/codex issue 31212](https://github.com/openai/codex/issues/31212#issuecomment-5635622083) | Tracing the ChatGPT (Codex) desktop app's GPU shader-cache file storm, and the `--disable-gpu-shader-disk-cache` workaround (a Chromium command-line switch) that PoolWatch's Codex shortcut passes. | A public comment: credit only |
| [Sysinternals RAMMap](https://learn.microsoft.com/sysinternals/downloads/rammap) | Nothing: PoolWatch recognises a scheduled task of yours that runs it, and never ships, starts or changes RAMMap. | Sysinternals licence terms, which do not allow redistributing it |
| `pooltag.txt` ([Debugging Tools for Windows](https://learn.microsoft.com/windows-hardware/drivers/debugger/)) | Pool tag names, read at run time from your own Debugging Tools install when it is there; never shipped. PoolWatch's built-in tag table is its own short descriptions; a few entries are the standard names of kernel object types and read the same as `pooltag.txt`'s (such as "Event objects"). | Part of the Windows SDK, not redistributed |
| Icons and fonts | Nothing: PoolWatch's icons are its own work, the windows use Segoe UI (Windows' own font, not shipped), and any installer image that is not PoolWatch's own is Inno Setup's, under its licence above. | none needed |

## What was checked

For each package above: the `<license>` element of its `.nuspec` in the NuGet package (all `MIT` expressions); the
`LICENSE.TXT` / `LICENSE` and `THIRD-PARTY-NOTICES.TXT` files the package carries where it has them (the Extensions
packages, System.Management and the runtime packs; **TraceEvent and NETCore.Client carry none** — I listed the TraceEvent
package's entries and found no licence, notice, readme or redist text file, only the `.nuspec`, its `build/` and
`buildTransitive/` `.props` files, the `lib/` managed DLLs with their XML API documentation, the `build/native/` DLLs,
and NuGet's own packaging files and package signature); the version resources and Authenticode signers of the DLLs in a
framework-dependent build (every one is signed by Microsoft Corporation); and which assemblies the build actually copies
(`System.Reflection.TypeExtensions` and the other TraceEvent dependencies resolve to the shared framework and are not
shipped).

Re-checked on 2026-10-28 for the installer release: every package version then listed against `packages.lock.json`
(unchanged); the .NET 10.0.14 runtime packs (Microsoft.NETCore.App.Runtime.win-x64 carries `LICENSE.TXT` and
`THIRD-PARTY-NOTICES.TXT`, Microsoft.WindowsDesktop.App.Runtime.win-x64 carries `LICENSE` only); Inno Setup's licence as
published at jrsoftware.org; the licence files of the two token-leak repositories; and PoolWatch's 48 built-in tag
descriptions against `pooltag.txt` from the Windows 10 SDK Debugging Tools (7 short object-type names read the same; the
rest are PoolWatch's own words).

Re-checked on 2026-11-09, for 1.0.0 with TraceEvent 4.0.0 and System.Management 10.0.14: every package version above
against `packages.lock.json` and against the files a build copies (its `PoolWatch.deps.json`). TraceEvent 4.0.0 ships the
same four managed DLLs, and its two native DLLs are byte for byte the ones 3.1.30 carried, so their versions above are
unchanged (the package only dropped `x86\KernelTraceControl.Win61.dll`, for Windows 7, which the x64 build never copied).
Microsoft.Diagnostics.NETCore.Client 0.2.661903 needs only Microsoft.Extensions.Logging.Abstractions, which needs only
Microsoft.Extensions.DependencyInjection.Abstractions: the other four Extensions packages are no longer shipped. Each
new package's `.nuspec` declares MIT; the two Extensions packages carry `LICENSE.TXT` (the text below) and
`THIRD-PARTY-NOTICES.TXT`, System.Management 10.0.14 only `THIRD-PARTY-NOTICES.TXT`, and TraceEvent 4.0.0 and
NETCore.Client 0.2.661903 neither. The Authenticode signature of each of the ten third-party DLLs the build copies was
verified with Windows' `WinVerifyTrust` (the signature and its certificate chain; revocation was not checked): the six
whose bytes changed (`Microsoft.Diagnostics.Tracing.TraceEvent.dll`, `Microsoft.Diagnostics.FastSerialization.dll`,
NETCore.Client's, both Extensions DLLs and System.Management's) and the four that did not (`Dia2Lib.dll`,
`TraceReloggerLib.dll` and the two native DLLs). Each signature is valid, and each signer's organisation is Microsoft
Corporation (the certificates that sign the Extensions DLLs and System.Management are named .NET).

Re-checked on 2026-11-27, for TraceEvent 4.0.2 (from 4.0.0): its `.nuspec` differs from 4.0.0's only in the version and
the release-notes link, so it declares the same MIT licence, copyright and dependencies, which resolve as before
(Microsoft.Diagnostics.NETCore.Client 0.2.661903, and `System.Reflection.TypeExtensions`, not shipped): no other row
changes. The package holds the same files as 4.0.0, still with no licence, notice, readme or redist text file. Only
`Microsoft.Diagnostics.Tracing.TraceEvent.dll`, `Microsoft.Diagnostics.FastSerialization.dll` and TraceEvent's XML API
documentation changed; `Dia2Lib.dll`, `TraceReloggerLib.dll` and the two native DLLs are byte for byte 4.0.0's, so the
native DLLs' versions above are unchanged. The two changed DLLs carry valid Authenticode signatures (PowerShell's
`Get-AuthenticodeSignature`), signed by Microsoft Corporation, file version 4.0.2.

Re-checked on 2026-11-29, for System.Management 10.0.15 (from 10.0.14): its `.nuspec` differs from 10.0.14's only in the
version, the source commit in its `<repository>` element, and the version of its one dependency, System.CodeDom, which
moved with it (10.0.14 to 10.0.15, for net8.0, net9.0, net10.0 and .NETStandard 2.0). It declares the same MIT licence,
copyright and project URL. The app's and the launcher's lock files hold no System.CodeDom for either version (the Windows
Desktop runtime provides it, and restore prunes it at any 10.0 patch, as the project file says; no restore was run for
this check, since CI's locked restore checks that), so they hold the same packages as before: no other row changes. The package
holds the same files as 10.0.14, and still only the `THIRD-PARTY-NOTICES.TXT` with no licence file: that file, its
readme (`PACKAGE.md`), its icon and its XML API documentation are byte for byte 10.0.14's. Apart from the `.nuspec` and
NuGet's own packaging files and package signature, only the `System.Management.dll` of each target framework changed,
and the build-time targets file, whose compatibility warning names the package's version. The `System.Management.dll`
in `runtimes\win\lib\net10.0` (the one for this build's target framework and runtime, `net10.0-windows` and `win-x64`)
carries a valid Authenticode signature (PowerShell's `Get-AuthenticodeSignature`), signed by .NET, Microsoft
Corporation, file version 10.0.1526.53008 (product version 10.0.15); the `lib\net10.0` copy is signed the same way. The
package as downloaded has the SHA-512 that nuget.org lists for it. The files were read from the package itself: no
build was made for this check, so which file a build copies was not looked at again.

The NativeAOT compiler packages (Microsoft.DotNet.ILCompiler and runtime.win-x64.Microsoft.DotNet.ILCompiler), whose
runtime parts the launcher carries, are not in this repository's lock files: only CI's publish of the launcher downloads
them, for the .NET 10 patch of the SDK it uses. What was checked is their source: dotnet/runtime builds them with the
same package settings as its runtime packs (its root `Directory.Build.props`: `PackageLicenseExpression` MIT,
`LicenseFile` LICENSE.TXT and `PackageThirdPartyNoticesFile` THIRD-PARTY-NOTICES.TXT); CI lists the libraries the
launcher's link takes from them, from the linker's map. No such package was opened here: CI copies the `LICENSE` and
`THIRD-PARTY-NOTICES` files of the packages its publish used into both builds, and stops the build if either is missing.

## Licence texts

**TraceEvent, Microsoft.Diagnostics.NETCore.Client** (these packages carry no licence file: the standard MIT text, with
the copyright holder from their package metadata)

```
MIT License

Copyright (c) Microsoft Corporation.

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

**Microsoft.Extensions.\*, System.Management, the .NET runtime and Windows Desktop runtime** (as in the `LICENSE.TXT` /
`LICENSE` of the Extensions packages and the runtime packs; System.Management 10.0.15 carries only its
`THIRD-PARTY-NOTICES.TXT` and declares the same MIT licence)

```
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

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

**Inno Setup** (the licence text as published at jrsoftware.org/files/is/license.txt, checked 2026-10-28; the copy in the
Inno Setup version used is the one that applies)

```
Inno Setup License
==================

Except where otherwise noted, all of the documentation and software included in the Inno
Setup package is copyrighted by Jordan Russell.

Copyright (C) 1997-2026 Jordan Russell. All rights reserved.
Portions Copyright (C) 2000-2026 Martijn Laan. All rights reserved.

This software is provided "as-is," without any express or implied warranty. In no event shall
the author be held liable for any damages arising from the use of this software.

Permission is granted to anyone to use this software for any purpose, including commercial
applications, and to alter and redistribute it, provided that the following conditions are met:

1. All redistributions of source code files must retain all copyright notices that are currently
   in place, and this list of conditions without modification.

2. All redistributions in binary form must retain all occurrences of the above copyright notice
   and web site addresses that are currently in place (for example, in the About boxes).

3. The origin of this software must not be misrepresented; you must not claim that you wrote
   the original software. If you use this software to distribute a product, an acknowledgment
   in the product documentation would be appreciated but is not required.

4. Modified versions in source or binary form must be plainly marked as such, and must not
   be misrepresented as being the original software.


Jordan Russell
jr-2020 AT jrsoftware.org
https://jrsoftware.org/
```
