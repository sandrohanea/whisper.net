# Contributing to Whisper.net

Thanks for your interest in improving Whisper.net! This guide describes how the project is organised, how to get a development environment running, and the expectations for pull requests.

## Table of contents
- [Project scope and etiquette](#project-scope-and-etiquette)
- [Repository layout](#repository-layout)
- [Prerequisites](#prerequisites)
- [Getting the source](#getting-the-source)
- [Working with native runtimes](#working-with-native-runtimes)
- [Building the managed code](#building-the-managed-code)
- [Running tests](#running-tests)
- [Coding style](#coding-style)
- [Updating dependencies](#updating-dependencies)
- [Submitting pull requests](#submitting-pull-requests)

## Project scope and etiquette
- Use GitHub issues to report bugs or request features. For security-sensitive reports, please follow the disclosure process described in [`SECURITY.md`](SECURITY.md).
- Whisper.net targets .NET 10, .NET 11, and .NET Standard 2.0 with bindings to the [`whisper.cpp`](https://github.com/ggerganov/whisper.cpp) native library. Please keep contributions focused on these goals.
- Be respectful and collaborative. Discussions in issues and pull requests should stay on-topic and constructive.

## Repository layout
The repository combines managed code, native build tooling, and samples:
- `Whisper.net/` – the main library (`Whisper.net.csproj`).
- `tests/` – unit tests and MAUI UI tests. Test assets live under `tests/TestData`.
- `examples/` – sample applications demonstrating runtime integration scenarios.
- `runtimes/` – MSBuild targets and prebuilt artifacts for native runtimes (CPU, CUDA, Vulkan, CoreML, etc.).
- `whisper.cpp/` – git submodule containing the upstream C/C++ implementation.
- `tools/` – supporting tooling such as the dependency checker.
- Root `CMakeLists.txt` and `Makefile` contain scripts for building the native runtimes on many platforms.

Understanding this structure helps you place new code and tests where maintainers expect them.

## Prerequisites
The minimum toolchain varies depending on what you plan to build:

| Component | Requirement |
|-----------|-------------|
| .NET SDK | Install the .NET 11 SDK to build the solution and the .NET 10 runtime to run the tools and tests. |
| IDE/editor | Visual Studio 2026, Visual Studio Code, Rider, or any editor that honours `.editorconfig`. |
| Native build tools | CMake ≥ 3.10 and a compiler toolchain for your target platform when building runtimes from source (see [`Makefile`](Makefile) for platform-specific switches). |
| Optional | Android/iOS tooling if you are working on MAUI or mobile runtimes. |

Install platform SDKs (CUDA, Vulkan SDK, Xcode, etc.) if you are modifying the respective runtimes.

## Getting the source
Clone the repository and initialise the `whisper.cpp` submodule:

```bash
git clone https://github.com/sandrohanea/whisper.net.git
cd whisper.net
git submodule update --init --recursive
```

Keep the submodule on the revision pinned in `.gitmodules`. When proposing updates, include rationale and test coverage for all affected platforms.

## Working with native runtimes
Most features depend on native runtimes placed under `runtimes/Whisper.net.Runtime*`. If you do not want to build every flavour locally, download the prebuilt artifacts:

```bash
dotnet run --project tools/RestoreNativeLibraries
```

The restorer selects `preview-nativelibs-<whisper.cpp short SHA>-<12-character input fingerprint>`. CI runs the restorer with `--write-identity` to compute the same tag from the [native inputs](.github/scripts/native-inputs.txt) without downloading any binaries. By default, the tool downloads and extracts each preview once under the primary checkout's `.whisper/native-runtimes/` cache, which is shared by all linked Git worktrees. It then copies the artifacts into the current worktree. Use `--check` to inspect the current state, `--force` to replace a damaged cache entry, or `--no-cache` to use a temporary download.

Preview artifacts are only suitable for managed-only development. The `Makefile` documents how to build each runtime manually. If you modify native code, native build inputs, or runtime packaging, re-run the relevant make targets (e.g. `make linux`, `make windows`, `make wasm`) and update the copied binaries in `runtimes/` accordingly.

### Native builds in CI

PRs targeting `main` and pushes to `main` reuse the preview for .NET changes when the pinned `whisper.cpp` revision and native build inputs match. Changes to CMake, Makefiles, `windows-scripts.ps1`, the submodule or native build workflows trigger a full native build. CI also rebuilds if the preview is missing or fails validation. Documentation-only changes skip this workflow.

To force a build, run **CI (Native + dotnet)** with **RebuildNative** checked. Scheduled runs, non-Release configurations and **BuildCuda** runs always rebuild. CUDA remains opt-in. Only full Release builds on pushes or manual runs on `main` publish previews. Changing a native input creates a new tag and local cache entry even when the pin stays the same. Rebuilding identical inputs refreshes the same tag. PRs use the matching preview or their own build artifacts and never publish releases.

## Building the managed code
Restore and build from the solution root:

```bash
dotnet restore Whisper.net.slnx
# Build everything without MAUI-specific targets
dotnet build Whisper.net.slnx -c Release
```

To include the .NET 10 and 11 mobile targets, install the [mobile workloads](tests/README.md) and pass `-p:USE_WHISPER_MAUI=true` to `dotnet build`.

## Running tests
Run the cross-platform unit tests after updating any code:

```bash
# Uses the native runtimes copied under runtimes/
dotnet test tests/Whisper.net.Tests/Whisper.net.Tests.csproj
```

The tests run on .NET 10 and .NET 11. Windows also runs them on .NET Framework 4.8 to cover the .NET Standard 2.0 build. When running on hardware without AVX instructions, set `-p:USE_WHISPER_NOAVX_TESTS=true` so the test project consumes the No-AVX runtime targets.

Build the .NET 11 MAUI test app with the Android or iOS toolchain, then run it with [XHarness](tests/README.md). For Android, run the following command.

```bash
USE_WHISPER_MAUI=true USE_WHISPER_MAUI_TESTS=true dotnet build tests/Whisper.net.Tests.Maui/Whisper.net.Tests.Maui.csproj -f net11.0-android
```

Please ensure new features include automated tests whenever possible, and update `tests/TestData` cautiously because assets are shared between projects.

## Coding style
We rely on the repository-wide `.editorconfig` for formatting and code-style rules:
- Use four spaces for indentation in C#, `var` for locals, and file-scoped namespaces where appropriate.
- Keep nullable reference types enabled and prefer idiomatic C# features such as pattern matching and using declarations.
- Favour descriptive names, explicit disposal via `IDisposable`, and guard clauses over deeply nested conditionals.
- Follow the existing layout in files like [`WhisperFactory.cs`](Whisper.net/WhisperFactory.cs) when introducing new APIs.

Please run `dotnet format` (or enable automatic formatting in your editor) before committing.

## Updating dependencies
The repository uses [Central Package Management](https://learn.microsoft.com/nuget/consume-packages/Central-Package-Management) via [`Directory.Packages.props`](Directory.Packages.props). Update versions there instead of individual project files.

When adding a new package dependency, confirm that it is compatible with all target frameworks. Avoid adding references that break `netstandard2.0` unless absolutely necessary.

## Submitting pull requests
1. Create a topic branch from `main`.
2. Keep commits focused and write clear messages describing *why* the change is necessary.
3. Update documentation (including this file and `readme.md`) when behaviour or tooling changes.
4. Run the relevant builds and tests locally. Mention the commands you ran in the PR description.
5. Ensure CI passes. Changes to native code must pass the platform builds defined in [`.github/workflows`](.github/workflows/).
6. Be responsive to maintainer feedback and keep discussions in the PR thread.

Thank you for helping make Whisper.net better!
