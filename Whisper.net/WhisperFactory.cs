// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.LibraryLoader;
using Whisper.net.Internals;
using Whisper.net.Internals.ModelLoader;
using Whisper.net.Internals.Native;

#pragma warning disable CS0618 // Compatibility with the original first-use runtime settings.
namespace Whisper.net;

/// <summary>
/// A factory for creating <seealso cref="WhisperProcessorBuilder"/> used to initialize the process.
/// </summary>
/// <remarks>
/// The factory is loading the model and it is reusing it across all the processors.
/// </remarks>
public sealed class WhisperFactory : IDisposable
{
    private readonly IWhisperProcessorModelLoader loader;
    private readonly Lazy<IntPtr> contextLazy;
    private readonly WhisperModelFamily modelFamily;
    private readonly INativeWhisper? nativeWhisper;
    private readonly INativeParakeet? nativeParakeet;
    private readonly ModelLifetime lifetime;

    /// <summary>The selected runtime for this model. Device selection does not imply full GPU offload.</summary>
    public RuntimeLibrary? SelectedRuntime { get; }

    /// <summary>Snapshot of registered dynamic backends, including registrations without a usable GPU.</summary>
    public static IReadOnlyList<RuntimeLibrary> GetRegisteredBackends() => DynamicRuntime.RegisteredBackends();

    /// <summary>Choose from dynamically packaged backends in order. Include Cpu to permit CPU fallback.</summary>
    public static WhisperRuntime WithRuntime(params RuntimeLibrary[] runtimes) => new(null, runtimes);

    /// <summary>Use a trusted directory containing a complete, ABI-compatible dynamic native build.</summary>
    public static WhisperRuntime WithCustomRuntime(string directory, params RuntimeLibrary[] runtimes)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Provide a native runtime directory.", nameof(directory));
        }
        var path = Path.GetFullPath(directory);
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException(path);
        }
        return new WhisperRuntime(path, runtimes);
    }

    /// <summary>
    /// Wait for all factories and processors to be disposed, then unregister dynamic ggml backends.
    /// New factories are rejected while draining. Native modules and legacy bindings stay resident.
    /// </summary>
    public static Task UnloadRuntimeAsync(CancellationToken cancellationToken = default)
        => RuntimeLifetime.UnloadAsync(null, cancellationToken);

    /// <summary>
    /// Wait for all factories, processors and tracked native work, then unregister one dynamic backend.
    /// Other backends stay registered. Native modules stay mapped.
    /// </summary>
    /// <remarks>
    /// Removing a GPU can renumber other devices, so this also waits for users of unrelated backends.
    /// An absent backend is a no-op after the wait. Cpu and CpuNoAvx share one CPU registration.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Another unload is pending or an accelerator still needs CPU.</exception>
    /// <exception cref="NotSupportedException">The backend only supports the legacy loader.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The backend is unknown.</exception>
    public static Task UnloadBackendAsync(RuntimeLibrary backend, CancellationToken cancellationToken = default)
        => RuntimeLifetime.UnloadAsync(backend, cancellationToken);

    private WhisperFactory(IWhisperModelLoader source, WhisperFactoryOptions options, WhisperRuntime? runtime)
    {
        modelFamily = options.ModelFamily;
        var useDefault = runtime == null;
        runtime ??= DynamicRuntime.Default(modelFamily);
        if (runtime != null)
        {
            var host = DynamicRuntime.Select(runtime, ref options, out var selected);
            SelectedRuntime = selected;
            if (useDefault)
            {
                if (modelFamily == WhisperModelFamily.Whisper)
                {
                    RuntimeOptions.LoadedLibrary ??= selected;
                }
                else
                {
                    RuntimeOptions.LoadedParakeetLibrary ??= selected;
                }
            }
            nativeWhisper = host.Whisper;
            nativeParakeet = host.Parakeet;
        }
        else if (modelFamily == WhisperModelFamily.Parakeet)
        {
            nativeParakeet = ParakeetLibrary.NativeParakeet;
            SelectedRuntime = RuntimeOptions.LoadedParakeetLibrary;
        }
        else
        {
            nativeWhisper = WhisperLibrary.NativeWhisper;
            SelectedRuntime = RuntimeOptions.LoadedLibrary;
        }

        loader = new ManagedWhisperProcessorModelLoader(source, options);
        lifetime = new ModelLifetime(ReleaseModel);
        contextLazy = new Lazy<IntPtr>(LoadNativeContext);
        if (!options.DelayInitialization)
        {
            try
            {
                _ = contextLazy.Value;
            }
            catch
            {
                loader.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Returns the information about the loaded native runtime.
    /// </summary>
    /// <remarks>
    /// This information includes support of the features like AVX, AVX2, AVX512, CUDA, etc.
    /// </remarks>
    /// <exception cref="Exception"></exception>
    public static string? GetRuntimeInfo() => GetRuntimeInfo(WhisperModelFamily.Whisper);

    /// <summary>
    /// Returns information about the loaded native runtime for the selected model family.
    /// </summary>
    public static string? GetRuntimeInfo(WhisperModelFamily modelFamily)
    {
        if (modelFamily is not (WhisperModelFamily.Whisper or WhisperModelFamily.Parakeet))
        {
            throw new ArgumentOutOfRangeException(nameof(modelFamily));
        }
        lock (RuntimeLifetime.Gate)
        {
            var host = DynamicRuntime.Metadata(modelFamily);
            var systemInfoPtr = modelFamily == WhisperModelFamily.Whisper
                ? (host?.Whisper ?? WhisperLibrary.NativeWhisper).WhisperPrintSystemInfo()
                : (host?.Parakeet ?? ParakeetLibrary.NativeParakeet).Parakeet_Print_System_Info();
            return MarshalUtils.GetString(systemInfoPtr);
        }
    }

    /// <summary>
    /// Returns an enumerable of the supported languages.
    /// </summary>
    /// <returns></returns>
    public static IEnumerable<string> GetSupportedLanguages()
    {
        var nativeWhisper = DynamicRuntime.Metadata(WhisperModelFamily.Whisper)?.Whisper ?? WhisperLibrary.NativeWhisper;
        for (var i = 0; i < nativeWhisper.Whisper_Lang_Max_Id(); i++)
        {
            var languagePtr = nativeWhisper.Whisper_Lang_Str(i);
            var language = MarshalUtils.GetString(languagePtr);
            if (!string.IsNullOrEmpty(language))
            {
                // Null suppression is redundant, but some CS8603 false positives are reported by the analyzer when using the yield return + string from MarshalUtils.GetString.
                yield return language!;
            }
        }
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a buffer in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="path">The path to the model.</param>
    /// <returns>An instance to the same builder.</returns>
    /// <remarks>
    /// If you don't know where to find a ggml model, you can use <seealso cref="Ggml.WhisperGgmlDownloader"/> which is downloading a model from huggingface.co.
    /// </remarks>
    public static WhisperFactory FromPath(string path)
    {
        return FromPath(path, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a path in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="path">The path to the model.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    /// <remarks>
    /// If you don't know where to find a ggml model, you can use <seealso cref="Ggml.WhisperGgmlDownloader"/> which is downloading a model from huggingface.co.
    /// </remarks>
    public static WhisperFactory FromPath(string path, WhisperFactoryOptions options)
    {
        return FromModelLoader(new WhisperFileModelLoader(path), options);
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a buffer in memory in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="memory">The memory buffer with the model.</param>
    /// <returns>An instance to the same builder.</returns>
    /// <remarks>
    /// If you don't know where to find a ggml model, you can use <seealso cref="Ggml.WhisperGgmlDownloader"/> which is downloading a model from huggingface.co.
    /// </remarks>
    public static WhisperFactory FromBuffer(Memory<byte> memory)
    {
        return FromBuffer(memory, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a buffer in memory in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="memory">The memory buffer with the model.</param>
    /// <param name="options">Thhe options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    /// <remarks>
    /// If you don't know where to find a ggml model, you can use <seealso cref="Ggml.WhisperGgmlDownloader"/> which is downloading a model from huggingface.co.
    /// </remarks>
    public static WhisperFactory FromBuffer(Memory<byte> memory, WhisperFactoryOptions options)
    {
        return FromModelLoader(new WhisperMemoryModelLoader(memory), options);
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a stream in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="stream">The stream containing the model.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when the factory is disposed.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperFactory FromStream(Stream stream, bool leaveOpen = false)
    {
        return FromStream(stream, WhisperFactoryOptions.Default, leaveOpen);
    }

    /// <summary>
    /// Creates a factory that uses the ggml model from a stream in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="stream">The stream containing the model.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when the factory is disposed.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperFactory FromStream(Stream stream, WhisperFactoryOptions options, bool leaveOpen = false)
    {
        return FromModelLoader(new WhisperStreamModelLoader(stream, leaveOpen), options);
    }

    /// <summary>
    /// Creates a factory that uses a managed model loader in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="modelLoader">The managed model loader.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperFactory FromModelLoader(IWhisperModelLoader modelLoader)
    {
        return FromModelLoader(modelLoader, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses a managed model loader in order to create <seealso cref="WhisperProcessorBuilder"/>.
    /// </summary>
    /// <param name="modelLoader">The managed model loader.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperFactory FromModelLoader(IWhisperModelLoader modelLoader, WhisperFactoryOptions options)
    {
        return Create(modelLoader, options, null);
    }

    internal static WhisperFactory Create(IWhisperModelLoader modelLoader, WhisperFactoryOptions options, WhisperRuntime? runtime)
    {
        options.Validate();
        RuntimeLifetime.Register();
        try
        {
            return new WhisperFactory(modelLoader, options, runtime);
        }
        catch
        {
            RuntimeLifetime.Release();
            throw;
        }
    }

    /// <summary>
    /// Creates a builder that can be used to initialize the whisper processor.
    /// </summary>
    /// <returns>An instance to a new builder.</returns>
    /// <exception cref="ObjectDisposedException">Throws if the factory was already disposed.</exception>
    /// <exception cref="WhisperModelLoadException">Throws if the model couldn't be loaded.</exception>
    public WhisperProcessorBuilder CreateBuilder()
    {
        using var lease = lifetime.Acquire();
        var context = contextLazy.Value;
        if (context == IntPtr.Zero)
        {
            throw new WhisperModelLoadException("Failed to load the whisper model.");
        }

        var builder = modelFamily == WhisperModelFamily.Parakeet
            ? new WhisperProcessorBuilder(context, nativeParakeet!)
            : new WhisperProcessorBuilder(context, nativeWhisper!);
        builder.Lifetime = lifetime;
        builder.SelectedRuntime = SelectedRuntime;
        return builder;
    }

    public void Dispose() => lifetime.Dispose();

    private void ReleaseModel()
    {
        try
        {
            if (contextLazy.IsValueCreated && contextLazy.Value != IntPtr.Zero)
            {
                if (modelFamily == WhisperModelFamily.Parakeet)
                {
                    nativeParakeet!.Parakeet_Free(contextLazy.Value);
                }
                else
                {
                    nativeWhisper!.Whisper_Free(contextLazy.Value);
                }
            }
        }
        finally
        {
            try
            {
                loader.Dispose();
            }
            finally
            {
                RuntimeLifetime.Release();
            }
        }
    }

    private IntPtr LoadNativeContext()
    {
        using var call = RuntimeLifetime.EnterCall();
        return modelFamily == WhisperModelFamily.Parakeet
            ? loader.LoadNativeParakeetContext(nativeParakeet!)
            : loader.LoadNativeContext(nativeWhisper!);
    }
}
