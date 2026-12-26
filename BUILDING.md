# Building River Bots 2 0.5b

This is the source for River Bots 2 version 0.5b (beta). It builds the same three files the release ships: `winhttp.dll`, `RiverBots.Bootstrap.dll`, and `RiverBots.dll`.

The game itself is not included. You need your own copy of River City Girls 2 on PC, version 1.0.2. The managed assemblies from `RCG2_Data\Managed` are only read at compile time. They are not copied into the output, and they are not part of this source package.

## Native loader (`src/loader`)

Cross-compile with [llvm-mingw](https://github.com/mstorsjo/llvm-mingw), or any mingw-w64 clang/gcc that can target x86_64-w64-windows.

The 0.5b release loader was built with:

- llvm-mingw 20261104 (LLVM 23.1.5), UCRT, Ubuntu 22.04 x86_64 host
- URL: https://github.com/mstorsjo/llvm-mingw/releases/download/20261104/llvm-mingw-20261104-ucrt-ubuntu-22.04-x86_64.tar.xz
- SHA256: `919380403de87dca3c581c2053230cd298af5e891286628ba0613b7fed370926`

`src/loader/build.sh` uses `x86_64-w64-mingw32-clang` and `x86_64-w64-mingw32-windres` from `PATH`. If those tools are not already on `PATH`, point `MINGW` at the unpacked llvm-mingw folder:

```bash
export MINGW=/path/to/llvm-mingw-20261104-ucrt-ubuntu-22.04-x86_64
./src/loader/build.sh
```

The script writes `build/winhttp.dll`.

`winhttp.def` and `exports.c` are generated from the export table of a Windows 10 System32 `winhttp.dll` (70 named exports, ordinals 1-70). If you need to regenerate them, parse that system DLL and re-run the generator. Do not ship System32's DLL. The generated files are already in this source.

## Managed plugin

Use the .NET SDK 8. The projects target `netstandard2.0` (C# 8). The 0.5b release DLLs were built with .NET SDK 8.0.427.

Copy the game's managed assemblies from `RCG2_Data\Managed` into `managed/` next to `src/`, or pass `-p:GameManaged=/path/to/Managed`.

`vendor/` already contains the HarmonyX, MonoMod, and Mono.Cecil assemblies used by 0.5b. They come from official BepInEx 5.4.23.6, not from HarmonyX 2.16.1.

```bash
dotnet build src/RiverBots.Bootstrap/RiverBots.Bootstrap.csproj -c Release
dotnet build src/RiverBots/RiverBots.csproj -c Release
```

The managed outputs are:

- `src/RiverBots.Bootstrap/bin/Release/RiverBots.Bootstrap.dll`
- `src/RiverBots/bin/Release/RiverBots.dll`

## Harmony / MonoMod / Mono.Cecil

River Bots 2 0.5b uses the assemblies bundled in official BepInEx 5.4.23.6 win_x64 (`BepInEx\core\`). Those assemblies target the .NET 2.0/3.5 profile and work on Unity 2019 Mono. BepInEx itself is not included and is not required to run the mod.

If `vendor/` is missing those files, take them from:

- Zip: https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip
- SHA256: `6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755`
- HarmonyX 2.9.0 (`0Harmony.dll` SHA256 `1a21cc03424fc82c3dd1346905d16494536b9595ae4162228d99fb7c285c1031`)
- MonoMod.RuntimeDetour 22.1.29.1
- MonoMod.Utils 22.1.29.1
- Mono.Cecil 0.10.4.0

Copy those seven DLLs into `vendor/`. See `vendor/README.txt` for the per-file hashes. Do not use MonoMod.Core, MonoMod.Backports, MonoMod.Iced, or MonoMod.ILHelpers. Do not substitute HarmonyX 2.16.1; that stack does not initialize on this game's Mono.

## Default settings

`RiverBots.ini` in this package is the default settings file from the 0.5b release. Every bot is off. The game creates this file on first launch if it is missing.

## Comparing with the release

The managed projects set `Deterministic` and do not write a pdb. A rebuild with the same SDK and the same game assemblies should match the release DLLs.

Release SHA-256:

```
872C092407B54DF0098BEB055BDA246DF3F46C8729873C9548FE9A19C6D36F90  RiverBots.dll
B6C9066A34E46681FD33E79D82CB6FEDC510EF26E2C8B5884F1229850E12F4D5  RiverBots.Bootstrap.dll
2697567124CF61A45CB62D502515CD5B122B0C51B26CCD20334683D5DBDAB906  winhttp.dll
```

If a hash differs, the usual cause is a different compiler or SDK version.

## Log analysis tools

`tools/summarize_logs.py` and `tools/make_sample_logs.py` are plain Python 3 (standard library only). They were used with the detailed training logs from earlier test builds. River Bots 2 0.5b does not write those detailed logs, so these tools are not needed to use the release. `make_sample_logs.py` writes a small synthetic log set so the summarizer can be tried without playing.

## Install

This package is source, not an install-ready mod. Build the three files above, then copy them in with the vendor libraries and the default ini, the same way the release zip is installed. See README.md.
