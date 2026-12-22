Running tests for Whisper.net

This document explains how to run the test suites locally, what you need installed, and optional environment variables that can improve reliability when downloading models.

Prerequisites
- Install the .NET 11 SDK and the .NET 10 runtime to run both desktop test targets.
- Internet access: Some tests download Whisper ggml models on first run.
- Platform specifics for native runtimes may apply (see root readme for runtime prerequisites).
- Alternative: fully offline/local runs. You can pre-download a model once and point tests to it (see Offline/local model cache section below).

Test projects
- tests/Whisper.net.Tests: xUnit tests for .NET 10 and .NET 11 on Windows, Linux, and macOS, plus .NET Framework 4.8 on Windows.
- tests/Whisper.net.Tests.Maui: .NET 11 MAUI tests that target Android and iOS simulators (primarily exercised in CI).

Basic usage
- Run all tests in the main solution:
  - dotnet test ./Whisper.net.slnx
- Run only the core tests:
  - dotnet test ./tests/Whisper.net.Tests/Whisper.net.Tests.csproj

The same core project runs [dynamic backend tests](../docs/dynamic-backends.md#tests-and-measurements) with `dotnet test ./tests/Whisper.net.Tests -p:USE_WHISPER_DYNAMIC_TESTS=true -c Release`. Build the dynamic runtime and set `WHISPER_TEST_MODEL_PATH` first. This mode isolates the shared registry from legacy packages and model fixtures.

Running tests from IDEs
- Visual Studio 2026: Open Whisper.net.slnx and use Test Explorer to run tests. Ensure required SDKs/workloads are installed (see root README and DEVELOPMENT.md).
- JetBrains Rider: Open the solution and use the Unit Tests tool window. Rider discovers xUnit tests automatically; you can filter by project.
- Visual Studio Code: Use the Dev Containers extension for a preconfigured environment or install the C# extensions and .NET SDKs locally. Run tests via the integrated terminal (dotnet test) or configure tasks.

Model downloads during tests
- The xUnit tests download a small ggml model (e.g., tiny) when needed. Files are saved to your OS temp directory and cleaned up by the test fixture.
- To reduce rate limiting from Hugging Face when downloading models, you may set an access token via HF_TOKEN.

Offline/local model cache (no network)
- Pre-download the models expected by tests into a directory.
- The easiest way to populate the cache is with the repository downloader:
  - PowerShell: `$env:WHISPER_TEST_MODEL_PATH = "$PWD\.test-models"; dotnet run --project .\tools\DownloadModelForTests\DownloadModelForTests.csproj`
  - Bash: `WHISPER_TEST_MODEL_PATH="$PWD/.test-models" dotnet run --project ./tools/DownloadModelForTests/DownloadModelForTests.csproj`
- Point tests to that directory:
  - `WHISPER_TEST_MODEL_PATH=/full/path/to/test-models`
- The directory should contain model files such as `ggml-tiny-noquantization.bin`, `ggml-tiny-q5_0.bin`, `ggml-silero-v6.2.0.bin`, and `ggml-parakeet-tdt-0.6b-v3-q4_0.bin`.
- CI runs the same downloader and publishes these files in the `test-models` artifact. The Linux Parakeet integration test consumes that artifact from `runtimes`, alongside the Whisper models.

Environment variables
- HF_TOKEN (optional)
  - Purpose: Adds an Authorization header to Hugging Face model downloads to avoid rate limiting.
  - Examples:
    - Bash: export HF_TOKEN=hf_xxx
    - PowerShell: $env:HF_TOKEN = "hf_xxx"
- PARAKEET_SYNTHETIC_TEST_MODEL_PATH (optional)
  - Full path to `whisper.cpp/models/for-tests-ggml-parakeet-tdt.bin`. Enables the small native smoke test that runs Whisper and Parakeet in the same process.
- PARAKEET_TEST_MODEL_PATH (optional)
  - Full path to `ggml-parakeet-tdt-0.6b-v3-q4_0.bin` from the [`sandrohanea/whisper.net` v5 mirror](https://huggingface.co/sandrohanea/whisper.net/resolve/v5/parakeet/ggml-parakeet-tdt-0.6b-v3-q4_0.bin). Enables real Parakeet transcription coverage; the test verifies SHA-256 `aa7fe2f5fb47d863ca23e8b1d490632d63a2599f515268b6d6bd656158dad45e`.

MAUI tests (advanced)
- Install the workloads with `dotnet workload install maui tvos --version 11.0.101` and set `USE_WHISPER_MAUI=true` and `USE_WHISPER_MAUI_TESTS=true` before building `Whisper.net.Maui.Tests.slnx`.
- Android
  - Requires Java 21, the Android SDK, an API 24 or newer emulator, and (optionally) xharness if you want to reproduce CI flows locally.
  - Example CI command (runs inside GitHub Actions):
    - xharness android test --app=./maui-build-artifacts/net11.0-android/com.companyname.whisper.net.tests.maui-Signed.apk -p com.companyname.whisper.net.tests.maui -i com.companyname.whisper.net.tests.maui.AndroidMauiTestInstrumentation -o=./test-results/android
- iOS (macOS only)
  - Requires Xcode, iOS simulators, and xharness to mirror CI execution.
  - Example CI command:
    - xharness apple test --app=./maui-build-artifacts/net11.0-ios/iossimulator-arm64/Whisper.net.Tests.Maui.app --output-directory=./test-results/ios --target=ios-simulator-64 --device="iPhone 18 Pro" --timeout "00:30:00"
  - CI uses Xcode 27.2 with the iOS 27.0 simulator runtime. It creates the configured device if needed, waits for it to finish booting, and passes its UDID to XHarness. The runtime version and device name are configured once in `.github/workflows/dotnet-maui.yml`.
- Tip: For most local development, it is sufficient to run tests/Whisper.net.Tests. MAUI tests are primarily validated in CI.
- Docs: Dotnet XHarness documentation: https://github.com/dotnet/xharness

Native runtime usage in tests
- By default, tests use the native runtimes from the NuGet packages (no manual setup required).
- If you are developing native code locally and want tests to pick up your local builds instead of NuGet, see the root README section “Building The Runtime” and ensure your build output matches the expected runtimes layout under ./runtimes, or override probing as appropriate.

Troubleshooting
- Slow or failing downloads:
  - Set HF_TOKEN to avoid rate limiting by Hugging Face when fetching models.
  - Or run fully offline using WHISPER_TEST_MODEL_PATH as described above.
- Native runtime issues:
  - See the Runtimes Description and prerequisites in the root readme for OS-specific dependencies.

Links
- Root README: ../readme.md
- CI workflows (reference for environment variables and commands): .github/workflows/
- XHarness docs: https://github.com/dotnet/xharness
