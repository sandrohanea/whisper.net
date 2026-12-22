// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.LibraryLoader;

namespace Whisper.net.Internals;

// A factory retains its model until the last processor has released its state.
// Builders acquire a reference only at Build(), so an abandoned builder can't block unloading.
internal sealed class ModelLifetime(Action release) : IDisposable
{
    private readonly object gate = new();
    private int references = 1;
    private bool closed;

    public IDisposable Acquire()
    {
        lock (gate)
        {
            if (closed)
            {
                throw new ObjectDisposedException("Factory");
            }
            references++;
            return new Lease(this);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed)
            {
                return;
            }
            closed = true;
        }
        Release();
    }

    private void Release()
    {
        lock (gate)
        {
            if (--references != 0)
            {
                return;
            }
        }
        release();
    }

    private sealed class Lease(ModelLifetime owner) : IDisposable
    {
        private ModelLifetime? retained = owner;
        public void Dispose() => Interlocked.Exchange(ref retained, null)?.Release();
    }
}

internal static class RuntimeLifetime
{
    internal static readonly object Gate = new();
    private static int owners;
    private static TaskCompletionSource<bool>? drain;
    private static int calls;

    public static void Register()
    {
        lock (Gate)
        {
            if (drain != null)
            {
                throw new InvalidOperationException("Runtime unloading is in progress.");
            }
            owners++;
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (--owners == 0 && calls == 0)
            {
                drain?.TrySetResult(true);
            }
        }
    }

    // ggml reads its device vectors during model loading, state creation and inference.
    // Parallel readers are fine. Never mutate the vectors from a concurrent request or callback.
    public static NativeCall EnterCall()
    {
        lock (Gate)
        {
            calls++;
            return new NativeCall();
        }
    }

    // Retain a reader before queueing. DisposeAsync can otherwise beat the worker to
    // its semaphore, and a cancelled enumerator can return while its worker is running.
    public static async Task<T> RunWorker<T>(Func<T> work, CancellationToken token)
    {
        using var call = EnterCall();
        return await Task.Factory.StartNew(work, token, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .ConfigureAwait(false);
    }

    public static void EnsureIdle()
    {
        if (calls != 0)
        {
            throw new InvalidOperationException("Register the requested backend before starting native work.");
        }
    }

    internal readonly struct NativeCall : IDisposable
    {
        public void Dispose()
        {
            lock (Gate)
            {
                if (--calls == 0 && owners == 0)
                {
                    drain?.TrySetResult(true);
                }
            }
        }
    }

    public static async Task UnloadAsync(RuntimeLibrary? backend, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (backend is RuntimeLibrary.CoreML or RuntimeLibrary.OpenVino)
        {
            throw new NotSupportedException($"{backend} uses the legacy loader and cannot be unregistered.");
        }
        if (backend.HasValue && !Enum.IsDefined(typeof(RuntimeLibrary), backend.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown backend.");
        }

        // Even selective removal can change global GPU ordinals held by unrelated contexts.
        TaskCompletionSource<bool> pending;
        lock (Gate)
        {
            if (drain != null)
            {
                throw new InvalidOperationException("Runtime unloading is already in progress.");
            }
            drain = pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (owners == 0 && calls == 0)
            {
                pending.TrySetResult(true);
            }
        }

        try
        {
            using var registration = cancellationToken.Register(() => pending.TrySetCanceled());
            await pending.Task.ConfigureAwait(false);
            lock (Gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureIdle();
                DynamicRuntime.Unregister(backend);
            }
        }
        finally
        {
            lock (Gate)
            {
                drain = null;
            }
        }
    }
}
