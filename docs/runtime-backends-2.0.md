# Dynamic native backends for Whisper.net 2.0

**Historical research and future options.** See the [1.10 implementation](dynamic-backends.md) for the actual package names, API, lifetime and test coverage.

Discussion draft · 20 December 2026 · [Whisper.net eb7fdcc](https://github.com/sandrohanea/whisper.net/tree/eb7fdccbe5cfd3ad2102f7360aed8621c0ea4902) · [whisper.cpp 96ec4d9](https://github.com/ggml-org/whisper.cpp/tree/96ec4d9823e9d0211944172da35f9f29134af990)

**Recommendation.** Keep one private ggml installation resident per desktop process. Let Whisper and Parakeet share it. Register compute plugins on demand and choose a device for each new model context. Give the application a separate process boundary when it needs to reclaim all native state or recover from a native crash.

[Issue #320](https://github.com/sandrohanea/whisper.net/issues/320) gives us a good acceptance test. A WPF app lists languages, transcribes on CPU, disposes the model, changes a setting and transcribes again without restarting. If it explicitly asks for Core ML on Windows, the second request must report that Core ML is unavailable. Quietly running on CPU would repeat the original bug.

| What the application wants | Proposed guarantee |
| --- | --- |
| Change device or backend | Create a factory with a new preference. Existing contexts retain their selections. Loading weights again costs time and may temporarily double memory use if both contexts stay alive. |
| Stop using an engine | Dispose processors and factories. Free native states, models and buffers once the last user finishes. Drivers, modules and caches can remain resident. |
| Reclaim the entire runtime, replace binaries, change incompatible builds or contain a driver crash | Exit a dedicated worker and start another. The host UI stays alive. A worker is optional and could ship separately. |

## What changed upstream

[ggml added dynamic backends in December 2024](https://github.com/ggml-org/llama.cpp/pull/10469). [whisper.cpp removed automatic loading in May 2025](https://github.com/ggml-org/whisper.cpp/pull/3196), giving applications control over timing and selection. The project's current pin already supports this design.

With [`BUILD_SHARED_LIBS=ON` and `GGML_BACKEND_DL=ON`][build], ggml builds backend modules linked against ggml-base. The ggml library holds the registry. A native OS load alone does not register a module. [`ggml_backend_load(path)`][load] opens it, checks an optional compatibility score, calls its initializer, checks the backend API version and registers its devices. The registry owns the module handle.

Two independent problems rule out a general-purpose `WhisperFactory.Unload()` today.

1. [Issue #575](https://github.com/sandrohanea/whisper.net/issues/575) reports a Windows abort even with no live model. [The pinned ggml-base initializer][terminate] installs a C++ terminate handler and guards against reinstalling the same pointer. Unmapping the base library can leave a stale handler. Setting `LoadedLibrary = null` in the current wrapper does not invalidate its cache.
2. [`ggml_backend_unload`][unload] removes devices and drops the registration handle. It has no general shutdown protocol for backend-owned threads. The [registry destructor][warning] deliberately leaves handles open for this reason. [Standalone ggml](https://github.com/ggml-org/ggml/blob/1b7fc2e968acd728a254926a97e673ce375e0942/src/ggml-backend-reg.cpp#L183-L192) and [newer whisper.cpp](https://github.com/ggml-org/whisper.cpp/blob/c331e9ca30b539cb5104150cabd654b6d6cd011c/ggml/src/ggml-backend-reg.cpp#L183-L192) retain the warning. Counting managed factories alone cannot establish that the module is safe to unmap.

Revisit physical in-process unload only for a backend with a documented shutdown contract, verified thread and callback teardown, and repeated load, inference and unload tests in disposable processes. Keep ggml-base pinned independently.

## Native feasibility test

I built the pinned upstream tree directly in a temporary directory on macOS arm64, bypassing Whisper.net's packaging and managed bindings. The build used Release, shared libraries, dynamic backends, `GGML_NATIVE=OFF`, Metal and BLAS enabled, and OpenMP disabled. Both engine dylibs imported the same ggml and ggml-base dylibs according to `otool -L`. CPU, BLAS and Metal came out as **.so** modules on macOS. I registered CPU and Metal by absolute path and left BLAS unregistered.

| Test with the upstream JFK sample | Observed result |
| --- | --- |
| Query `whisper_lang_max_id()` before loading CPU | Returned 99 with zero backends registered. |
| Load CPU, transcribe with Whisper tiny, free the context, add Metal, transcribe, then recreate on CPU | Identical text all three times. Native weight logs showed CPU → MTL0 → CPU. Repeated successfully with flash attention enabled. |
| Initialize Parakeet TDT 0.6B Q4_0 on CPU after those runs | One transcription segment with both backends still registered. |
| Preload both plugins, keep CPU and Metal Whisper models alive using `_no_state`, create and free a state per call | Four alternating calls returned identical text and native logs confirmed the expected backend each time. |
| Run two separate Whisper contexts concurrently, CPU on the full 11-second sample and Metal on its first 7 seconds | All 10 pairs overlapped for 36.8–61.4 ms per pair. All 20 transcripts matched their respective sequential baselines. |

For the parallel test, I initialized both states sequentially before releasing two native threads together. Each called `whisper_full_with_state` with three compute threads, flash attention disabled and its own context and state. I measured elapsed call overlap, without profiling simultaneous hardware utilization. [Upstream's thread-safety contract](https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/include/whisper.h#L45-L46) requires separate contexts for concurrent calls. Use two factories. Keep registration and teardown outside active inference.

A separate sandboxed run enumerated Metal successfully but failed a buffer allocation and aborted in `ggml_backend_buffer_is_host`. The same test with GPU access succeeded. A registered device alone cannot prove successful inference. Concurrent state initialization, managed concurrency, physical unload, Windows, Linux, CUDA, Vulkan and managed publishing remain unverified.

To reproduce the native build from a checkout with the submodule initialized, run the following on macOS arm64.

```sh
cmake -S whisper.cpp -B build/backend-study -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON \
  -DGGML_BACKEND_DL=ON -DGGML_NATIVE=OFF -DGGML_OPENMP=OFF \
  -DGGML_METAL=ON -DGGML_BLAS=ON -DWHISPER_BUILD_TESTS=OFF \
  -DWHISPER_BUILD_EXAMPLES=OFF -DWHISPER_BUILD_SERVER=OFF
cmake --build build/backend-study
otool -L build/backend-study/bin/libwhisper.dylib build/backend-study/bin/libparakeet.dylib
```

For the overlapping-context test, load `libggml-cpu.so` and `libggml-metal.so` from that build via `ggml_backend_load`. Create two tiny contexts with `whisper_init_from_file_with_params_no_state`, setting `use_gpu` to false and true respectively and `gpu_device` to 0. Alternate `whisper_init_state`, `whisper_full_with_state` and `whisper_free_state` on those contexts using English greedy decoding and the same 16 kHz mono samples. Verify both the text and the backend logs before freeing the contexts.

## A backward-compatible path for 1.10.0

**Ship selection as an opt-in feature in 1.10.** The package split and registry work can proceed independently of removing the static API. Reserve the replacement API below for a possible future major release.

Keep all current `WhisperFactory` methods and the layout of the public `WhisperFactoryOptions` struct. Add a named entry point that returns an immutable configuration with the familiar factory methods. This avoids introducing ambiguous overloads for existing calls such as `FromPath(path, default)`. The configuration holds preferences only and owns no native resources.

```csharp
// Existing 1.x code continues to use the cached default for this engine.
RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
using (var first = WhisperFactory.FromPath(model))
{
    await TranscribeAsync(first);
}

// Proposed 1.10 API for the next job, without mutating global settings.
var selected = WhisperFactory.WithRuntime(RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu);
using var next = selected.FromPath(model, WhisperFactoryOptions.Default);
await TranscribeAsync(next);
```

| Contract | 1.10 behavior |
| --- | --- |
| Existing factory calls | Keep first-use caching separately for Whisper and Parakeet, forced-runtime checks and bypass semantics, custom paths, and the existing meanings of `UseGpu` and `GpuDevice`. |
| Explicit selection | Copy the ordered list. Support path, buffer, stream and custom loaders. Validate against the chosen model family. A single candidate requests that backend. Include CPU explicitly to permit CPU fallback. Reject conflicting forced settings or incompatible host-owned bindings with a clear error. |
| Diagnostics | Keep `LoadedLibrary` and `LoadedParakeetLibrary` scoped to the legacy defaults, including the manual loading bypass. Add a per-factory selection report. An explicit selection never rewrites another factory's state. |
| Metadata | A language query must not block a later explicit selection on the new runtime. Preserve legacy behavior for old native bundles. |
| NuGet | Keep package IDs, including NoAvx, CUDA variants and AllRuntimes. Use dependencies to share assets once publish tests pass. Detect new sets by manifest. Retain the old loader for complete legacy sets and custom layouts. Never combine binaries from the two layouts. |
| Unsupported configurations | Keep legacy calls working. Reject unsupported explicit changes before native execution. This includes switching engine flavors or CUDA major versions after an incompatible choice has been pinned. No public unload method. |

This solves the settings UI use case in #320 with a small opt-in edit. Reassigning `RuntimeLibraryOrder` after first use still has no effect on existing static calls. A process using the new package layout must coordinate both entry points through the same registry from the first load. If an old bundle is already bound, explain which matching package upgrade is needed.

Before calling this compatible, run a public API comparison against 1.9.6, run an already compiled 1.9.6 consumer against 1.10, and rebuild the unchanged examples. Exercise manual loading, first-use metadata, forced selection, NativeAOT diagnostics, mixed managed/native versions and transitive NuGet publishing. Test existing and explicit calls in both orders. If a package transition breaks those cases, ship the new native layout under opt-in package IDs first.

## Possible future major-version API

Today [WhisperLibrary](../Whisper.net/Internals/WhisperLibrary.cs) and [ParakeetLibrary](../Whisper.net/Internals/ParakeetLibrary.cs) each cache one load result. Enumerating [GetSupportedLanguages](../Whisper.net/WhisperFactory.cs), querying runtime info or creating a VAD factory can initialize Whisper before the first transcription. Delayed initialization defers the model only. [NativeLibraryLoader](../Whisper.net/LibraryLoader/NativeLibraryLoader.cs) chooses a directory of binaries. The successful dependency handles have no persistent managed owner. Changing static settings cannot safely reverse this.

Keep the familiar factory entry points. A possible 2.0 surface is shown below. Names are illustrative.

```csharp
var languages = WhisperFactory.GetSupportedLanguages().ToArray();

using (var cpu = WhisperFactory.FromPath(model,
    new WhisperFactoryOptions { Backend = Backend.Cpu }))
{
    await TranscribeAsync(cpu);
}

using var accelerated = WhisperFactory.FromPath(model, new WhisperFactoryOptions
{
    Backend = Backend.Prefer(Backend.Cuda, Backend.Vulkan, Backend.Cpu)
});
await TranscribeAsync(accelerated);
```

- **Selection.** Snapshot the ordered preference and device selector when creating the factory, including delayed initialization. Resolve before loading weights. A single explicit GPU request fails if it cannot be selected. An ordered list permits fallback only to listed candidates. Preserve a documented automatic default for callers that omit options.
- **Diagnostics.** Separate installed assets, registered devices, the requested device and confirmed use. Return a per-factory selection report with attempted paths, rejected candidates and reasons. Return a snapshot of languages without selecting a GPU. Runtime info reports the current registry without triggering a default selection.
- **Strictness.** Upstream can continue on CPU after GPU initialization fails. A strict GPU guarantee needs native confirmation during state creation, potentially a small upstream change. Until then expose selection separately from actual use and mark unverified cases. Do not promise every operation runs on the GPU. Fall back before consuming a model stream. Retrying after a partial read requires a fresh or rewindable source. An abort requires a process boundary.
- **Migration.** Replace mutable `RuntimeLibraryOrder`, forced variants and writable `LoadedLibrary` flags with factory options, read-only results and an explicit host configuration for custom paths or externally owned libraries. Map `UseGpu=false` to CPU and replace the ambiguous integer `GpuDevice` with a backend-relative device selector. CUDA 12/13 and CPU instruction sets are binary variants. Keep an advanced variant override with compatibility checks. Expose encoder selection separately.

## Ownership and concurrency

1. **One registry owner.** Load the private base and registry once, then engines as needed. Resolve functions from those exact libraries. Ensure every engine and plugin binds to the same base. Different .NET assembly load contexts can share native globals, so require a single coordinating host or reject conflicting initialization. Keep externally supplied handles borrowed.
2. **Register one compatible CPU first.** [Whisper's weight selection][weights] dereferences the CPU device even for GPU requests. Reject missing CPU support before calling native model APIs. Use explicit manifest paths for optional plugins. [Automatic discovery][scan] can search the working directory, and even the directory-specific helper honors `GGML_BACKEND_PATH`. Record failures without poisoning future factory creation.
3. **Map devices explicitly.** Find the requested registration and its device. Walk the global device sequence, counting only GPU and integrated GPU entries, to obtain the ordinal consumed by [Whisper][devices] and [Parakeet][parakeet]. Metal appeared as registry name `MTL` in the experiment. Keep registrations stable. CPU mode sets `use_gpu=false`. Both engines can still initialize registered ACCEL devices such as BLAS, so treat these as host policy.
4. **Control mutation.** The registry contains shared vectors without visible synchronization. Initially permit new registrations only while idle, including no active models, VAD, callbacks or metadata reads. Allow a host to preload a set before serving requests. If a missing plugin is requested while busy, return an actionable error. Reuse already registered devices without changing the registry.
5. **Protect lifetimes.** A factory owns a model. Processors and active calls retain it until their states and callbacks finish. Invalidate unused builders when the factory closes. Cover async cancellation, delayed creation, VAD, borrowed UTF-8 data and native logging. Today's [builder](../Whisper.net/WhisperProcessorBuilder.cs) receives a raw context pointer. A factory count alone misses these users.
6. **Preserve throughput.** Both engines call `ggml_log_set` during backend initialization, and [ggml stores one callback and user pointer][logger]. Use one rooted logging bridge for both. Audit concurrent writes and readers, including state creation during another transcription. Test parallel inference against 1.x before adopting shared binaries. If safe sharing requires serializing all inference, keep engine isolation until the native issue is fixed.

## Build and package once per compatible target

[The current CMake wrapper](../CMakeLists.txt) suffixes ggml binaries by engine. [PR #601](https://github.com/sandrohanea/whisper.net/pull/601) already reuses CUDA compilation work for Parakeet. [The Windows build](../windows-scripts.ps1) and [Linux build](../Makefile) still stage separate sets of binaries. Preserve the [llama.cpp collision fix](https://github.com/sandrohanea/whisper.net/pull/252) with a single Whisper.net-specific name for each shared library across both engines.

```mermaid
flowchart LR
    W[Whisper] --> R[Private ggml registry]
    P[Parakeet] --> R
    R --> B[Private ggml-base]
    R -. loads .-> C[One CPU variant]
    R -. loads on demand .-> G[CUDA, Vulkan or Metal]
    C --> B
    G --> B
```

| Proposed package | Native assets and dependencies |
| --- | --- |
| `Whisper.net.Runtime.Ggml` | Private ggml-base, registry and CPU variants per RID. Include a baseline and one optimized variant where justified. |
| `Whisper.net.Runtime` and `Whisper.net.Runtime.Parakeet` | Each adds its own engine and depends on the same exact Ggml package version. CPU installation remains one reference. |
| `Whisper.net.Backend.Vulkan`, `.Cuda12`, `.Cuda13`, `.Metal` | One module per compatible RID and toolkit, shared across engines. Depend on Ggml. Keep heavy GPU assets optional. |
| Existing accelerated package IDs and `AllRuntimes` | Transition to dependency-only packages combining the appropriate engine and backend. Keep platform splits where they save downloads. |

Build both engines in one CMake tree per RID and ABI. Use a single shared core artifact. For separate CUDA toolchains, build just the matching plugin target against the same headers and base import library where possible. Upstream CMake makes each module depend on ggml-base, so independent jobs may still rebuild it until the build consumes the prebuilt target. Enforce one published owner and measure build time separately from package size.

**Size estimate.** I counted uncompressed native libraries in the local `eacbd82` cache, an older build, for the two engines with CPU and Vulkan installed. The estimate retains one copy per role using existing sizes. It excludes extra CPU variants, symbols, models, CUDA and compression. The files require relinking before they can be shared.

| RID | Existing 18 files | Estimated 6 files | Potential reduction |
| --- | ---: | ---: | ---: |
| win-x64 | 107.70 MiB | 52.39 MiB | ~51% |
| linux-x64 | 111.94 MiB | 53.76 MiB | ~52% |

The largest saving comes from sharing Vulkan across engines. Each Windows copy accounted for 50.28 MiB. A Whisper-only CPU install could grow if we ship two CPU modules. Measure that case separately before folding in NoAvx.

### Packaging constraints

- **Compatibility.** Generate a manifest per component containing RID, pinned source revision, build identity, ABI, variant and exact filename. Validate compatibility before native initialization. ggml's API version check runs after calling the plugin initializer. Use distinct filenames for CUDA 12 and 13, allow both to be installed and select at most one successfully registered CUDA variant per process until coexistence is proven.
- **Deployment.** Use RID-specific native assets with unique names where feasible. [The .NET SDK flattens native subdirectories](https://learn.microsoft.com/nuget/create-packages/native-files-in-net-packages#native-assets). If retaining isolated directories, generate explicit transitive build and publish targets. Verify Windows dependency resolution, Linux SONAME and origin-relative paths, macOS install names, signing and module extensions. Update the restore tool and dependency checker to use the manifest.
- **CPU.** Start with a conservative baseline for the entire core and both engines. [`GGML_CPU_ALL_VARIANTS`][cpu] is useful for evaluation. Ship a measured subset. With explicit loading, try compatible variants in priority order and stop after one succeeds. [x86 scoring][score] omits OS support checks. Keep managed checks for OS vector support and validate every enabled feature, including BMI2 where applicable.
- **Metal and flash attention.** Today's macOS arm64 CPU package already contains Metal. The existing Metal NuGet supplies shader assets. Preserve Apple defaults deliberately. The [dynamic build][build] omits some compile-time defines used for [Whisper KV cache padding][padding]. Test long audio, flash attention and CUDA before assuming equivalence from a short Metal run.
- **Core ML and OpenVINO.** [The current encoder integrations][encoders] are Whisper build options. The ggml OpenVINO plugin has different semantics. Keep separate Whisper engine builds initially, choose one flavor per process, and move [the OpenVINO state check](../Whisper.net/WhisperProcessor.cs#L660) from global flags to the bound engine. Investigate runtime-selectable encoders separately. Keep Parakeet's exclusions.
- **Other hosts.** Retain existing static Apple, Android and WASM binding paths. Offer selection only among available linked devices. Verify desktop NativeAOT, single-file extraction and .NET Standard separately. Preserve the current import path where dynamic function binding is unavailable.

## Decisions and next experiments

| Alternative | Benefit | Cost or limitation |
| --- | --- | --- |
| Keep complete bundles and add a reset method | Small public API change | Retains duplication and exposes the Windows unload failure. Reject. |
| Share desktop ggml and keep modules resident | Per-model selection and smaller multi-engine installs | Requires ABI coordination and shared-state tests. Recommended default. |
| Run each configuration in a worker | Clean teardown, fault containment, independent native versions | Startup, model reload, IPC and deployment overhead. Offer for hard isolation. |

1. **Start on Windows x64 with CPU and Vulkan.** Build a private shared core and two engines. Run the #320 sequence including language enumeration, unsupported Core ML, missing plugin, zero devices and CPU → Vulkan → CPU in a child test process. Confirm a single mapped base, correct device use and stable repeated disposal. Add a second ggml consumer to catch naming collisions.
2. **Prove the managed lifetime model.** Exercise delayed factories, model streams, retained builders, VAD, cancellation, log callbacks and mixed-engine parallel calls. Track peak and steady-state RAM, VRAM, handles, latency and throughput against 1.x. Gate the shared registry on correctness and concurrency.
3. **Prove packaging.** Add Linux, macOS, both CUDA toolkits, no-AVX hardware and mixed package versions. Test clean restore, publish and execution with CPU alone and both engines together. Compare compressed NuGet sizes, publish output and CI minutes. Ship a preview with migration examples before retiring old assets.

The first product decision is whether switching after disposal satisfies 2.0 or whether guaranteed reclamation also belongs in the first release. If reclamation is required, prioritize a worker alongside the shared backend work. The next decision is whether to support adding a new plugin while other models are live. Preloading plus idle-only registration gives a smaller initial concurrency contract.

[build]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/CMakeLists.txt#L381-L440
[load]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml-backend-reg.cpp#L220-L264
[unload]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml-backend-reg.cpp#L266-L295
[warning]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml-backend-reg.cpp#L176-L184
[terminate]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml.cpp#L16-L26
[weights]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/src/whisper.cpp#L1372-L1412
[devices]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/src/whisper.cpp#L1278-L1347
[parakeet]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/src/parakeet.cpp#L821-L889
[scan]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml-backend-reg.cpp#L480-L599
[logger]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml.c#L8084-L8092
[cpu]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/CMakeLists.txt#L489-L548
[score]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/ggml/src/ggml-cpu/arch/x86/cpu-feats.cpp#L263-L298
[padding]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/src/whisper.cpp#L1127-L1145
[encoders]: https://github.com/ggml-org/whisper.cpp/blob/96ec4d9823e9d0211944172da35f9f29134af990/src/CMakeLists.txt#L112-L157
