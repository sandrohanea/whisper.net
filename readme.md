# Whisper.net

Open-Source Whisper.net

Dotnet bindings for OpenAI Whisper made possible by [whisper.cpp](https://github.com/ggerganov/whisper.cpp)

## Build Status

| Build type | Build Status |
|----------|--------------|
| CI Status (Native + dotnet) | [![CI (Native + dotnet)](https://github.com/sandrohanea/whisper.net/actions/workflows/build-all.yml/badge.svg?branch=main)](https://github.com/sandrohanea/whisper.net/actions/workflows/build-all.yml) |

## Getting Started

To install Whisper.net with all the available runtimes, run the following command in the [Package Manager Console](http://docs.nuget.org/docs/start-here/using-the-package-manager-console):

```
    PM> Install-Package Whisper.net.AllRuntimes
```

Or add a package reference in your `.csproj` file:

```
    <PackageReference Include="Whisper.net.AllRuntimes" Version="1.9.6" />
```

`Whisper.net` is the main package that contains the core functionality but does not include any runtimes. `Whisper.net.AllRuntimes` includes all available Whisper and Parakeet runtimes, including CUDA 13 and CUDA 12 GPU builds.

### Supported .NET versions

Whisper.net targets .NET 10, .NET 11, and .NET Standard 2.0. The NuGet package also includes Android, iOS, Mac Catalyst, and tvOS builds for .NET 10 and .NET 11.

### Installing Specific Runtimes

To install a specific runtime, you can install them individually and combine them as needed. For example, to install the CPU runtime, add the following package references:

```
    <PackageReference Include="Whisper.net" Version="1.9.6" />
```
```
    <PackageReference Include="Whisper.net.Runtime" Version="1.9.6" />
```

## Runtimes Description

Whisper.net comes with multiple runtimes to support different platforms and hardware acceleration. Below are the available runtimes:

### Whisper.net.Runtime

The default runtime that uses the CPU for inference. It is available on all platforms and does not require any additional dependencies.

#### Examples:

 - [Simple usage example](https://github.com/sandrohanea/whisper.net/tree/main/examples/Simple)
 - [Simple usage example (without Async processing) ](https://github.com/sandrohanea/whisper.net/blob/main/examples/SimpleSync/Program.cs)
 - [NAudio integration for mp3](https://github.com/sandrohanea/whisper.net/blob/main/examples/NAudioMp3/Program.cs)
 - [NAudio integration for resampled wav](https://github.com/sandrohanea/whisper.net/blob/main/examples/NAudioResampleWav/Program.cs)
 - [Simple channel diarization](https://github.com/sandrohanea/whisper.net/blob/main/examples/Diarization/Program.cs)
 - [Blazor example](https://github.com/sandrohanea/whisper.net/tree/main/examples/BlazorApp)

#### Pre-requisites

 - Windows: Microsoft Visual C++ Redistributable for at least Visual Studio 2022 (x64) [Download Link](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170#latest-microsoft-visual-c-redistributable-version)
 - Windows 11 or Windows Server 2022 (or newer) is required
 - Linux: `libstdc++6`, `glibc 2.31`
 - macOS: TBD
 - For x86/x64 platforms, the CPU must support AVX, AVX2, FMA and F16C instructions. If your CPU does not support these instructions, you'll need to use the `Whisper.net.Runtime.NoAvx` runtime instead.

#### Supported Platforms

- Windows x86, x64, ARM64
- Linux x64, ARM64, ARM
- macOS x64, ARM64 (Apple Silicon)
- Android
- iOS
- MacCatalyst
- tvOS
- WebAssembly

### Whisper.net.Runtime.NoAvx

For CPUs that do not support AVX instructions.

#### Pre-requisites

 - Windows: Microsoft Visual C++ Redistributable for at least Visual Studio 2022 (x64) [Download Link](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170#latest-microsoft-visual-c-redistributable-version)
 - Windows 11 or Windows Server 2022 (or newer) is required
 - Linux: `libstdc++6`, `glibc 2.31`
 - macOS: TBD

#### Supported Platforms

- Windows x86, x64, ARM64
- Linux x64, ARM64, ARM

### Whisper.net.Runtime.Cuda

Contains the native whisper.cpp library with NVidia CUDA support enabled (built with the CUDA 13 toolchain).

#### Examples

 - [CUDA usage example](https://github.com/sandrohanea/whisper.net/tree/main/examples/NvidiaCuda)

#### Pre-requisites

- Everything from Whisper.net.Runtime pre-requisites
- NVidia GPU with CUDA support
- [CUDA Toolkit (>= 13.0.1)](https://developer.nvidia.com/cuda-downloads)

#### Supported Platforms

- Windows x64
- Linux x64

### Whisper.net.Runtime.Cuda12

Contains the native whisper.cpp library with NVidia CUDA support enabled, built against the CUDA 12 toolchain for systems that only provide CUDA 12.x drivers.

#### Examples

 - [CUDA usage example](https://github.com/sandrohanea/whisper.net/tree/main/examples/NvidiaCuda)

#### Pre-requisites

- Everything from Whisper.net.Runtime pre-requisites
- NVidia GPU with CUDA support
- [CUDA Toolkit (>= 12.4.1)](https://developer.nvidia.com/cuda-downloads)

#### Supported Platforms

- Windows x64
- Linux x64

### Whisper.net.Runtime.CoreML

Contains the native whisper.cpp library with Apple CoreML support enabled.

#### Examples:

- [CoreML example](https://github.com/sandrohanea/whisper.net/tree/main/examples/CoreML)

#### Supported Platforms

- macOS x64, ARM64 (Apple Silicon)
- iOS
- MacCatalyst

### Whisper.net.Runtime.OpenVino

Contains the native whisper.cpp library with Intel OpenVino support enabled.

#### Examples

- [OpenVino Example](https://github.com/sandrohanea/whisper.net/tree/main/examples/OpenVinoExample)

#### Pre-requisites

- Everything from Whisper.net.Runtime pre-requisites
- [OpenVino Toolkit (>= 2024.4)](https://github.com/openvinotoolkit/openvino)

#### Supported Platforms

- Windows x64
- Linux x64

### Whisper.net.Runtime.Vulkan

Contains the native whisper.cpp library with Vulkan support enabled.

#### Examples

- [Vulkan Example](https://github.com/sandrohanea/whisper.net/tree/main/examples/Vulkan)

#### Pre-requisites

- Everything from Whisper.net.Runtime pre-requisites
- A Vulkan-capable GPU and driver. On Linux, install the Vulkan loader (`libvulkan1` on Ubuntu).
- The Linux ARM64 build requires glibc 2.38 or newer and a version of libstdc++ that provides `GLIBCXX_3.4.32` (available on Ubuntu 24.04).

#### Supported Platforms

- Windows x64
- Linux x64, ARM64

### Parakeet runtimes

Parakeet uses a separate native engine and standalone package family. Install `Whisper.net.Runtime.Parakeet` for CPU inference, or the matching accelerated package:

| Backend | Package |
|---|---|
| CPU | `Whisper.net.Runtime.Parakeet` |
| CPU without AVX | `Whisper.net.Runtime.Parakeet.NoAvx` |
| CUDA 13 | `Whisper.net.Runtime.Parakeet.Cuda` |
| CUDA 12 | `Whisper.net.Runtime.Parakeet.Cuda12` |
| Vulkan | `Whisper.net.Runtime.Parakeet.Vulkan` |

Parakeet supports the same Windows, Linux, macOS, Android, Apple mobile, and WebAssembly platforms as the corresponding Whisper backend. CoreML and OpenVINO are Whisper-only.

Use the normal factory, builder, and processor workflow, but select the model family explicitly:

```csharp
using var factory = WhisperFactory.FromPath(modelPath, new()
{
    ModelFamily = WhisperModelFamily.Parakeet,
});
using var processor = factory.CreateBuilder().Build();
```

Whisper remains the default because Whisper and Parakeet model files cannot be reliably distinguished from their file header. Translation, language selection/detection, prompts, beam search, temperature fallback, token timestamps, native print options, Flash Attention, DTW, CoreML, and OpenVINO are not supported by the Parakeet engine; explicitly configuring them throws `NotSupportedException`. Voice activity detection (`WhisperVadFactory`) is a Whisper-only feature that always loads the Whisper native engine regardless of `WhisperFactoryOptions.ModelFamily`, so it cannot be paired with the Parakeet engine.

Parakeet results use the shared `SegmentData` and `WhisperToken` types. `SegmentData.Language` is empty and `NoSpeechProbability` is `float.NaN`; Whisper-only token fields are zero.

See the [Parakeet example](https://github.com/sandrohanea/whisper.net/tree/main/examples/Parakeet) for a complete transcription flow.

## Dynamic desktop backends (1.10 preview)

For per-factory selection on .NET 10 or 11, reference `Whisper.net` and `Whisper.net.Runtime.Dynamic` at matching versions. The dynamic runtime includes Whisper, Parakeet and CPU support. Both engines use the same ggml registry. Install additional backend packages as needed.

| Backend | Package | Targets |
| --- | --- | --- |
| CPU | `Whisper.net.Runtime.Dynamic` | Windows x64, Linux x64 and arm64, macOS x64 and arm64 |
| Metal | Included in the dynamic runtime | macOS arm64 |
| Vulkan | `Whisper.net.Backend.Vulkan` | Windows x64, Linux x64 and arm64 |
| CUDA 13 | `Whisper.net.Backend.Cuda13` | Windows and Linux x64 |
| CUDA 12 | `Whisper.net.Backend.Cuda12` | Windows and Linux x64 |

```csharp
using Whisper.net;
using Whisper.net.LibraryLoader;

// The preference list is copied. Reuse it across requests.
var accelerated = WhisperFactory.WithRuntime(RuntimeLibrary.Cuda, RuntimeLibrary.Vulkan);
using (var gpu = accelerated.FromPath(modelPath))
using (var cpu = WhisperFactory.WithRuntime(RuntimeLibrary.Cpu).FromPath(modelPath))
{
    Console.WriteLine(gpu.SelectedRuntime);
    await Task.WhenAll(TranscribeAsync(gpu, firstAudio), TranscribeAsync(cpu, secondAudio));
}

// Optional. After all processors and factories are disposed, unregister the plugins.
await WhisperFactory.UnloadRuntimeAsync();

static async Task TranscribeAsync(WhisperFactory factory, float[] samples)
{
    await using var processor = factory.CreateBuilder().Build();
    await foreach (var segment in processor.ProcessAsync(samples))
    {
        Console.WriteLine(segment.Text);
    }
}
```

- **Migrating macOS apps** — The original Apple runtime uses `RuntimeLibrary.Cpu` with `UseGpu = true` for Metal. This stays unchanged for legacy packages. With the dynamic runtime, `Cpu` forces CPU execution, even when `UseGpu` is enabled. Use `WhisperFactory.WithRuntime(RuntimeLibrary.Metal, RuntimeLibrary.Cpu)` to prefer Metal with CPU fallback on Apple silicon.
- On x64, both engines share the highest compatible [CPU module](docs/dynamic-backends.md#cpu-selection) available, even when using a GPU. The loader tries AVX-512, AVX2, AVX and then portable CPU. Request `RuntimeLibrary.CpuNoAvx` before the first dynamic call to force the portable module.
- Load the required backends before starting concurrent work. Use separate factories for simultaneous CPU and GPU jobs. Each context needs memory for its own weights.
- Append `RuntimeLibrary.Cpu` to allow CPU fallback during device selection. `GpuDevice` indexes GPUs within each candidate backend. `SelectedRuntime` reports selection. Driver failure, lack of memory and native CPU fallback can still affect execution.
- A C# diagnostic (`WN1001`) checks directly named backend constants against package references at build time. Device availability and preferences supplied through variables are resolved at runtime. Use `WithCustomRuntime(absoluteDirectory, RuntimeLibrary.Cpu)` for a trusted [custom dynamic build](docs/dynamic-backends.md).
- Call `await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Vulkan, cancellationToken)` to unregister only Vulkan and leave the other backends registered. Both unload methods wait for **all** factories and processors, including those using other backends, because removing a GPU can change the device numbers of the remaining GPUs. CPU must stay registered while any accelerator is registered.
- To switch devices, create a new factory. Unloading is optional. During unload, new factories are rejected. Dispose all factories, VAD objects and processors before awaiting unload, or dispose them from another task. A cancellation token cancels the wait. The native modules remain mapped for safety. Use a worker process if you need to release all driver resources or replace native binaries.
- Existing runtime packages, manual loading and mobile/WASM bindings remain available. Core ML and OpenVINO continue to use their existing packages. The old `RuntimeOptions` API is deprecated and retains its first-use behavior. Projects treating warnings as errors may need to handle CS0618.

## Multiple Runtimes Support

The following settings apply to the original 1.x packages.

You can install and use multiple runtimes in the same project. The runtime will be automatically selected based on the platform you are running the application on and the availability of the native runtime.

The following order of priority will be used by default:

1. `Whisper.net.Runtime.Cuda` (NVidia devices with CUDA 13 drivers installed)
2. `Whisper.net.Runtime.Cuda12` (NVidia devices with CUDA 12 drivers installed)
3. `Whisper.net.Runtime.Vulkan` (Windows x64, Linux x64 and ARM64 with Vulkan installed)
4. `Whisper.net.Runtime.CoreML` (Apple devices)
5. `Whisper.net.Runtime.OpenVino` (Intel devices)
6. `Whisper.net.Runtime` (CPU inference)
7. `Whisper.net.Runtime.NoAvx` (CPU inference without AVX support)

The loader automatically probes the CUDA runtimes in this order and validates the installed driver via `cudaRuntimeGetVersion`, so machines with only CUDA 12 drivers will transparently fall back to `Whisper.net.Runtime.Cuda12`.

Set `RuntimeOptions.RuntimeLibraryOrder` before the first call to `WhisperFactory`. Whisper.net caches the loaded runtime. Resetting `RuntimeOptions.LoadedLibrary` does not clear that cache. To switch backends on Windows, use a separate process because [unloading and reloading GGML can crash the process](https://github.com/sandrohanea/whisper.net/issues/575).

```csharp
RuntimeOptions.RuntimeLibraryOrder =
[
    RuntimeLibrary.CoreML,
    RuntimeLibrary.OpenVino,
    RuntimeLibrary.Cuda,
    RuntimeLibrary.Cuda12,
    RuntimeLibrary.Cpu
];
```

Setting `RuntimeLibraryOrder` changes the preferred order, but compatibility checks are still performed before a runtime is loaded. If your application performs its own hardware and software detection, you can force a runtime and bypass those checks:

```csharp
RuntimeOptions.ForcedRuntimeLibrary = RuntimeLibrary.Cpu;
```

Parakeet runtime selection is independent, so both engines can use different backends in the same process:

```csharp
RuntimeOptions.ParakeetRuntimeLibraryOrder =
[
    RuntimeLibrary.Vulkan,
    RuntimeLibrary.Cpu
];
RuntimeOptions.ForcedParakeetRuntimeLibrary = RuntimeLibrary.Cpu;
```

Set `ForcedRuntimeLibrary` before creating any `WhisperFactory`. Only the specified runtime will be considered; native library path resolution and loading will still occur normally, but automatic checks such as CPU instruction-set and CUDA availability detection will be skipped. The application is responsible for ensuring the selected runtime is compatible. Forcing an incompatible runtime can cause native library loading failures or process crashes due to unsupported CPU instructions.

### Native AOT and single-file publishing

Keep the published `runtimes` directory beside the executable. Whisper and Parakeet look for their native libraries relative to `AppContext.BaseDirectory`, even when the managed assemblies are bundled.

If a host loads Whisper.net from a separate plugin directory, set `RuntimeOptions.LibraryPath` or `RuntimeOptions.ParakeetLibraryPath` before the first call to `WhisperFactory`. The loader also searches for a `runtimes` directory beside the specified file.

On Windows and Linux x64, Native AOT can report AVX intrinsics as unavailable because of the managed application's instruction-set baseline. In that case the loader checks the CPU and operating system directly. You can keep the default baseline and automatic runtime selection.

If support cannot be verified (for example, when a Linux container restricts access to `/proc/cpuinfo`), install `Whisper.net.Runtime.NoAvx` or `Whisper.net.Runtime.Parakeet.NoAvx` alongside the corresponding CPU package for automatic fallback.

### Pluggable native runtimes
- Whisper.net can run with any compatible compilation of the native whisper.cpp libraries; the package Whisper.net.Runtime is just one of the possible builds we publish.
- You may build your own native binaries (CPU, CUDA, CoreML, OpenVINO, Vulkan, NoAvx) and use them with Whisper.net as long as their files are arranged under ./runtimes in the same layout as our NuGet packages. The NativeLibraryLoader will probe them at runtime.
- For reproducible builds, you can use the attached GitHub workflows as references or entry points to produce artifacts: .github/workflows/ (e.g., dotnet.yml, dotnet-noavx.yml, dotnet-maui.yml). These workflows compile and package native libraries across platforms and can be adapted for your needs.

## Versioning

Whisper.net follows semantic versioning.

Whisper.net `1.9.6` ships native runtimes built from [whisper.cpp v1.9.6](https://github.com/ggml-org/whisper.cpp/tree/96ec4d9823e9d0211944172da35f9f29134af990). Version numbers can differ between the projects. To find the exact native revision for any Whisper.net release, check the `whisper.cpp` submodule at that release's tag.

## Ggml Models

Whisper.net uses Ggml models to perform speech recognition and translation. You can find more about Ggml models [here](https://github.com/ggerganov/whisper.cpp/tree/master/models).

For easier integration, Whisper.net provides a Downloader using [Hugging Face](https://huggingface.co).

```csharp
var modelName = "ggml-base.bin";
if (!File.Exists(modelName))
{
    using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Base);
    using var fileWriter = File.OpenWrite(modelName);
    await modelStream.CopyToAsync(fileWriter);
}
```

`GetGgmlSileroVadModelAsync()` downloads [Silero VAD v6.3](https://github.com/snakers4/silero-vad/releases/tag/v6.3) by default. To use an older model, pass `SileroVadType.V6_2_0` or `SileroVadType.V5_1_2` and use the matching filename.

```csharp
var vadModelName = "ggml-silero-v6.3.0.bin";
if (!File.Exists(vadModelName))
{
    using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlSileroVadModelAsync();
    using var fileWriter = File.OpenWrite(vadModelName);
    await modelStream.CopyToAsync(fileWriter);
}

using var vadFactory = WhisperVadFactory.FromPath(vadModelName);
```

Parakeet TDT 0.6B v3 models are mirrored in [`sandrohanea/whisper.net` at `v6`](https://huggingface.co/sandrohanea/whisper.net/tree/v6/parakeet) in F32, F16, Q8_0, Q4_0, and Q4_K variants. Whisper, Parakeet, encoder, and VAD downloads all use the same fixed Hugging Face tag.

The mirrors preserve the converted files from [`ggml-org/parakeet-GGUF` at `35156454d1a39de06863303dd209fd2bed6ee079`](https://huggingface.co/ggml-org/parakeet-GGUF/tree/35156454d1a39de06863303dd209fd2bed6ee079). NVIDIA's original [Parakeet TDT 0.6B v3 weights](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) are licensed under [CC-BY-4.0](https://creativecommons.org/licenses/by/4.0/); the conversion repository declares MIT, which does not replace the original weights' attribution obligations. The mirror's [provenance and checksum manifest](https://huggingface.co/sandrohanea/whisper.net/blob/v6/parakeet/README.md) records both sources. For example, the Q4_0 model is approximately 356 MB:

```csharp
using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlParakeetModelAsync(
    ParakeetModelType.Tdt0_6B_V3,
    ParakeetQuantizationType.Q4_0);
using var fileWriter = File.Create("ggml-parakeet-tdt-0.6b-v3-q4_0.bin");
await modelStream.CopyToAsync(fileWriter);
```

Models can also be supplied from managed sources without writing native code. Use `FromStream`, `FromBuffer`, or implement `IWhisperModelLoader` when the model comes from a custom source:

```csharp
using var whisperModelStream = await GetWhisperModelStreamAsync();
using var whisperFactory = WhisperFactory.FromStream(whisperModelStream);

using var vadModelStream = await GetVadModelStreamAsync();
using var vadFactory = WhisperVadFactory.FromStream(vadModelStream);
```

To rebuild the 16 kHz Silero VAD model, run these commands from the repository root with the `whisper.cpp` submodule initialized. The Python package reports version `6.3`, so the command adds the zero patch number required by the GGML converter.

```powershell
python -m venv venv
.\venv\Scripts\Activate.ps1
python -m pip install silero-vad==6.3 numpy
python -c "import runpy, silero_vad; silero_vad.__version__ += '.0'; runpy.run_path('whisper.cpp/models/convert-silero-vad-to-ggml.py', run_name='__main__')" --output silero.bin
Rename-Item silero-v6.3.0-ggml.bin ggml-silero-v6.3.0.bin
```

The downloader expects `vad/ggml-silero-v6.3.0.bin` under the `v6` tag. For future updates, keep the existing models, add the new file, create a new Hugging Face tag, and update the downloader's shared model version. Leave existing tags in place.

### Environment variables for model downloads

- HF_TOKEN
  - Optional. If set, Whisper.net will add an Authorization header when downloading models from Hugging Face to avoid rate limiting.
  - Example:
    - Bash: `export HF_TOKEN=hf_xxx`
    - PowerShell: `$env:HF_TOKEN = "hf_xxx"`

## Usage

```csharp
using var whisperFactory = WhisperFactory.FromPath("ggml-base.bin");

using var processor = whisperFactory.CreateBuilder()
    .WithLanguage("auto")
    .Build();

using var fileStream = File.OpenRead(wavFileName);

await foreach (var result in processor.ProcessAsync(fileStream))
{
    Console.WriteLine($"{result.Start}->{result.End}: {result.Text}");
}
```

### Microsoft.Extensions.AI

`WhisperSpeechToTextClient` implements `ISpeechToTextClient`. For dependency injection, logging and OpenTelemetry, add the `Microsoft.Extensions.AI` package to your host and register the client with its service collection.

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Whisper.net;

#pragma warning disable MEAI001 // The speech-to-text APIs are experimental.
services.AddSpeechToTextClient(_ => new WhisperSpeechToTextClient("models/ggml-tiny.bin"))
    .UseLogging()
    .UseOpenTelemetry();
#pragma warning restore MEAI001
```

Inject `ISpeechToTextClient` and pass a 16 kHz PCM WAV stream to `GetTextAsync` or `GetStreamingTextAsync`. The caller owns the stream. Each streaming update represents one completed segment (`TextUpdated`) and includes its timestamps and original `SegmentData`.

```csharp
#pragma warning disable MEAI001
var options = new SpeechToTextOptions
{
    SpeechLanguage = "en-US",
    RawRepresentationFactory = _ => new Action<WhisperProcessorBuilder>(builder =>
        builder.WithPrompt("Whisper.net").WithSingleSegment())
};

using var audio = File.OpenRead("speech.wav");
var response = await client.GetTextAsync(audio, options);
Console.WriteLine(response.Text);
#pragma warning restore MEAI001
```

- Omit `TextLanguage` for transcription. Matching source and target languages also transcribe. Whisper supports translation to English with `WithTranslate()` or `TextLanguage = "en"`. Other translation targets throw `NotSupportedException`.
- Return an `Action<WhisperProcessorBuilder>` from `RawRepresentationFactory` to configure the new builder for each request, including `WithGrammar`, `WithSuppressRegex` and `WithCarryInitialPrompt`. The client applies the speech options after the action.
- For Parakeet, use `new WhisperSpeechToTextClient(path, new WhisperFactoryOptions { ModelFamily = WhisperModelFamily.Parakeet })` with a Parakeet runtime. Leave language selection, detection and translation unset.
- The model ID in metadata and responses is the file name without its directory. For a custom factory, use `new WhisperSpeechToTextClient(() => WhisperFactory.FromPath(path), modelId: "tiny")` to supply a telemetry label. Without a label, the factory overload leaves the ID unset. Each client uses one model.

### Grammar constraints

Use `WithGrammar` to guide Whisper decoding with GBNF rules, for example when recognizing a fixed set of voice commands:

```csharp
using var processor = whisperFactory.CreateBuilder()
    .WithLanguage("ro")
    .WithGrammar("""
        root ::= " "* ("pornește" | "oprește" | "continuă") [ .!?]*
        """)
    .Build();
```

`WithGrammar(gbnf, startRule: "root", penalty: 100f)` accepts literals, Unicode character classes and ranges (including negated classes), rule references, groups, alternatives, and `*`, `+`, `?` repetition. Rules are separated by newlines; `#` starts a comment. Invalid syntax, undefined rules, and left recursion are rejected before processing. The processor owns and releases native grammar memory.

Whisper subtracts the penalty from logits of incompatible tokens; this does not guarantee that every result is complete or valid. Restricting characters also does not guarantee a language when languages share an alphabet. Use a multilingual model and `WithLanguage` for foreign-language transcription; `WithTranslate()` requests English translation. Grammar constraints are unavailable for Parakeet.

## Documentation

You can find the documentation and code samples [here](https://github.com/sandrohanea/whisper.net).

- Development environment setup notes are available in DEVELOPMENT.md.

## Running tests

For instructions on running the test suites locally (including required .NET SDKs, optional environment variables like HF_TOKEN), see tests/README.md.

- Offline/local alternative: You can run tests fully locally without network by pre-downloading all ggml models required by tests and pointing tests to them via WHISPER_TEST_MODEL_PATH.
- MAUI tests use the Dotnet XHarness CLI to drive emulators/simulators. Docs: https://github.com/dotnet/xharness
- Native runtimes: By default, tests and are using the locally built native binaries instead, see “Building The Runtime” in DEVELOPMENT.md and ensure the output matches the expected runtimes layout.

## License

MIT License. See [LICENSE](https://github.com/sandrohanea/whisper.net/blob/main/LICENSE) for details.
