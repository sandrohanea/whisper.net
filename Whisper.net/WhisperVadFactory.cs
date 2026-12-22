// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.Internals;
using Whisper.net.Internals.ModelLoader;

namespace Whisper.net;

/// <summary>
/// A factory for creating <seealso cref="WhisperVadProcessorBuilder"/> used to initialize VAD processing.
/// </summary>
public sealed class WhisperVadFactory : IDisposable
{
    private readonly IWhisperProcessorModelLoader loader;
    private readonly ModelLifetime lifetime;
    private readonly Internals.Native.INativeWhisper nativeWhisper;

    private WhisperVadFactory(IWhisperProcessorModelLoader loader)
    {
        this.loader = loader;
        RuntimeLifetime.Register();
        lifetime = new ModelLifetime(Release);
        try
        {
            nativeWhisper = DynamicRuntime.Metadata(WhisperModelFamily.Whisper)?.Whisper ?? WhisperLibrary.NativeWhisper;
        }
        catch
        {
            lifetime.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a path in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="path">The path to the VAD model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromPath(string path)
    {
        return FromPath(path, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a path in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="path">The path to the VAD model.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromPath(string path, WhisperFactoryOptions options)
    {
        return FromModelLoader(new WhisperFileModelLoader(path), options);
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a buffer in memory in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="memory">The memory buffer with the VAD model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromBuffer(Memory<byte> memory)
    {
        return FromBuffer(memory, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a buffer in memory in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="memory">The memory buffer with the VAD model.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromBuffer(Memory<byte> memory, WhisperFactoryOptions options)
    {
        return FromModelLoader(new WhisperMemoryModelLoader(memory), options);
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a stream in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="stream">The stream containing the VAD model.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when the factory is disposed.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromStream(Stream stream, bool leaveOpen = false)
    {
        return FromStream(stream, WhisperFactoryOptions.Default, leaveOpen);
    }

    /// <summary>
    /// Creates a factory that uses the ggml VAD model from a stream in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="stream">The stream containing the VAD model.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when the factory is disposed.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromStream(Stream stream, WhisperFactoryOptions options, bool leaveOpen = false)
    {
        return FromModelLoader(new WhisperStreamModelLoader(stream, leaveOpen), options);
    }

    /// <summary>
    /// Creates a factory that uses a managed model loader in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="modelLoader">The managed model loader.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromModelLoader(IWhisperModelLoader modelLoader)
    {
        return FromModelLoader(modelLoader, WhisperFactoryOptions.Default);
    }

    /// <summary>
    /// Creates a factory that uses a managed model loader in order to create <seealso cref="WhisperVadProcessorBuilder"/>.
    /// </summary>
    /// <param name="modelLoader">The managed model loader.</param>
    /// <param name="options">The options for the factory and the loading of the model.</param>
    /// <returns>An instance to the same builder.</returns>
    public static WhisperVadFactory FromModelLoader(IWhisperModelLoader modelLoader, WhisperFactoryOptions options)
    {
        return new WhisperVadFactory(new ManagedWhisperProcessorModelLoader(modelLoader, options));
    }

    /// <summary>
    /// Creates a builder that can be used to initialize the whisper VAD processor.
    /// </summary>
    /// <returns>An instance to a new builder.</returns>
    /// <exception cref="ObjectDisposedException">Throws if the factory was already disposed.</exception>
    public WhisperVadProcessorBuilder CreateBuilder()
    {
        using var lease = lifetime.Acquire();
        return new WhisperVadProcessorBuilder(loader, nativeWhisper) { Lifetime = lifetime };
    }

    /// <inheritdoc />
    public void Dispose() => lifetime.Dispose();

    private void Release()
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
