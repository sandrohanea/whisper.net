// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.LibraryLoader;

namespace Whisper.net;

/// <summary>An immutable, reusable preference list for new model contexts.</summary>
public sealed class WhisperRuntime
{
    internal readonly string? DirectoryPath;
    internal readonly IReadOnlyList<RuntimeLibrary> Order;

    internal WhisperRuntime(string? directory, RuntimeLibrary[] order)
    {
        if (order == null || order.Length == 0)
        {
            throw new ArgumentException("Specify at least one runtime.", nameof(order));
        }
        Order = Array.AsReadOnly((RuntimeLibrary[])order.Clone());
        foreach (var runtime in Order)
        {
            if (!Enum.IsDefined(typeof(RuntimeLibrary), runtime))
            {
                throw new ArgumentOutOfRangeException(nameof(order), runtime, "Unknown runtime.");
            }
        }
        DirectoryPath = directory;
    }

    /// <summary>Load a model from a file using these preferences.</summary>
    public WhisperFactory FromPath(string path, WhisperFactoryOptions? options = null)
        => FromModelLoader(new WhisperFileModelLoader(path), options);

    /// <summary>Load a model from memory using these preferences.</summary>
    public WhisperFactory FromBuffer(Memory<byte> memory, WhisperFactoryOptions? options = null)
        => FromModelLoader(new WhisperMemoryModelLoader(memory), options);

    /// <summary>Load a model from a stream using these preferences.</summary>
    public WhisperFactory FromStream(Stream stream, WhisperFactoryOptions? options = null, bool leaveOpen = false)
        => FromModelLoader(new WhisperStreamModelLoader(stream, leaveOpen), options);

    /// <summary>Load a model from a custom source using these preferences.</summary>
    public WhisperFactory FromModelLoader(IWhisperModelLoader modelLoader, WhisperFactoryOptions? options = null)
        => WhisperFactory.Create(modelLoader, options ?? WhisperFactoryOptions.Default, this);
}
