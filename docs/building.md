# Platforms, building and testing

## Support matrix

| | |
|---|---|
| Runtime | `net10.0` |
| NativeAOT | `tests/OneRender.AotSmoke` published with warnings as errors and run on win-x64, linux-x64, linux-arm64, osx-arm64 (CI) |
| Trimming / WebAssembly | `tests/OneRender.WasmSmoke` published for `browser-wasm` with warnings as errors; the IL trim analysis is the check |
| Build and tests | win-x64, linux-x64, linux-arm64, osx-arm64 (CI) |

## Build and test

You need the .NET SDK named in `global.json` (a newer feature band also works).

```
dotnet restore OneRender.slnx
dotnet build --no-restore -c Release OneRender.slnx
dotnet test --no-build -c Release --solution OneRender.slnx
```

Build output goes to `artifacts/` at the repository root, or to the directory in the `ONERENDER_ARTIFACTS` environment variable. Smoke apps check ahead-of-time compilation and trimming:

```
dotnet publish tests/OneRender.AotSmoke -c Release -r linux-x64 -warnaserror
dotnet publish tests/OneRender.WasmSmoke -c Release -warnaserror
```

Use your own runtime identifier for the first (`win-x64`, `linux-arm64`, `osx-arm64`); NativeAOT on Linux needs `clang` and `zlib1g-dev`. Benchmarks: `bench/` ([benchmarks.md](benchmarks.md)). Fuzzing: `fuzz/README.md`. Packages: `dotnet pack OneRender.slnx -c Release -o <dir>`, then `python3 tools/ci/check-packages.py <dir>`.

The display list backends draw from is specified in `display-list.md`. A game engine that draws the list itself (atlas keys, damage, host scopes, test-harness helpers) starts at `game-hosts.md`.

