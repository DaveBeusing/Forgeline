# FORGELINE Pre-Alpha Developer Demo

[Documentation](https://github.com/DaveBeusing/Forgeline/blob/master/docs/README.md) · [Complete catalog](https://github.com/DaveBeusing/Forgeline/blob/master/docs/DocumentationIndex.md)

This demo includes Developer Tools. It is an unfinished Windows x64 build for
trying the game and its test tools. It does not establish release readiness.

## Start

1. Install the .NET 10 x64 runtime. Windows x64 and a Direct3D 12 graphics
   environment are required.
2. Extract the entire ZIP into a writable folder. Keep all adjacent files,
   including `assets` and `maps`; do not launch from inside the ZIP.
3. Run `ForgeLine.Client.exe`, choose a match and start it.
4. In a match, press **Escape → Developer Tools**. The Developer capability is
   compiled into this package and available without an additional launch flag.

## Test tools and saves

The Testing page provides free material costs, unlimited supply, instant
completion, unit spawning and resource grants where supported. These tools
change the match. A Developer save or replay using developer commands needs a
compatible Developer build; keep it separate from ordinary Public-build saves.

Find normal controls under **Escape → Controls**. Diagnostics are stored under
`%LOCALAPPDATA%\FORGELINE\diagnostics`.

## Package identity

`build-provenance.json` records the source commit, version, Developer variant
and qualified content identity. `manifest.sha256` contains individual file
checksums. The ZIP is accompanied by its SHA-256 checksum and provenance file.
Retain `RuntimeNotices.md` and the bundled license/third-party notices when
redistributing this demo.

Source and issue tracker: https://github.com/DaveBeusing/Forgeline
