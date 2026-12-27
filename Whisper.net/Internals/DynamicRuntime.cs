// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Runtime.InteropServices;
using Whisper.net.Internals.Native;
using Whisper.net.Internals.Native.Implementations;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace Whisper.net.Internals;

internal sealed class DynamicRuntime
{
    internal INativeWhisper? Whisper { get; private set; }
    internal INativeParakeet? Parakeet { get; private set; }

    private static readonly Lazy<WhisperRuntime?> whisperDefault = new(() => DefaultFor(WhisperModelFamily.Whisper));
    private static readonly Lazy<WhisperRuntime?> parakeetDefault = new(() => DefaultFor(WhisperModelFamily.Parakeet));

    public static WhisperRuntime? Default(WhisperModelFamily family) =>
        family == WhisperModelFamily.Whisper ? whisperDefault.Value : parakeetDefault.Value;

    // Prefer existing 1.x assets and host-owned bindings even when the new packages are installed.
    private static WhisperRuntime? DefaultFor(WhisperModelFamily family)
    {
#if !NETSTANDARD && !IOS && !TVOS && !ANDROID && !MACCATALYST
#pragma warning disable CS0618 // Snapshot the legacy options once per engine.
        var whisper = family == WhisperModelFamily.Whisper;
        var bypass = whisper ? RuntimeOptions.LoadedLibrary : RuntimeOptions.LoadedParakeetLibrary;
        var path = whisper ? RuntimeOptions.LibraryPath : RuntimeOptions.ParakeetLibraryPath;
        if (PackageDirectory != null && bypass == null && path == null && !NativeLibraryLoader.HasLegacyRuntime(family))
        {
            var forced = whisper ? RuntimeOptions.ForcedRuntimeLibrary : RuntimeOptions.ForcedParakeetRuntimeLibrary;
            var order = whisper ? RuntimeOptions.RuntimeLibraryOrder : RuntimeOptions.ParakeetRuntimeLibraryOrder;
            return new WhisperRuntime(null, forced.HasValue ? [forced.Value] : order.ToArray());
        }
#pragma warning restore CS0618
#endif
        return null;
    }

    internal static DynamicRuntime? Metadata(WhisperModelFamily family)
    {
#if NETSTANDARD
        return null;
#else
        lock (RuntimeLifetime.Gate)
        {
            // Metadata and VAD have no runtime selector. Follow an explicitly pinned custom
            // build before consulting the package defaults, even after backend unload.
            var customDirectory = shared is { packaged: false } ? shared.directory : null;
            if (customDirectory == null && Default(family) == null)
            {
                return null;
            }
            var options = new WhisperFactoryOptions { ModelFamily = family };
            return Select(new WhisperRuntime(customDirectory, [RuntimeLibrary.Cpu]), ref options, out _);
        }
#endif
    }

    internal static DynamicRuntime Select(WhisperRuntime configuration, ref WhisperFactoryOptions options,
        out RuntimeLibrary selected)
    {
#if NETSTANDARD
        throw new PlatformNotSupportedException("Dynamic backends require a modern desktop .NET runtime.");
#else
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("Dynamic backends require a desktop runtime.");
        }
        var root = configuration.DirectoryPath is string custom ? Path.TrimEndingDirectorySeparator(custom) : PackageDirectory
            ?? throw new DllNotFoundException("Install Whisper.net.Runtime.Dynamic or use WithCustomRuntime.");
        lock (RuntimeLifetime.Gate)
        {
            if (System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(DynamicRuntime).Assembly)
                is { } context && context != System.Runtime.Loader.AssemblyLoadContext.Default)
            {
                throw new NotSupportedException("Use the default assembly load context for the shared ggml registry.");
            }

            shared ??= new DynamicRuntime(root, configuration.DirectoryPath == null);
            if (!string.Equals(root, shared.directory, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A different native runtime directory is already pinned in this process.");
            }
            shared.LoadEngine(options.ModelFamily);
            selected = shared.Resolve(configuration.Order, ref options);
            return shared;
        }
#endif
    }

    internal static IReadOnlyList<RuntimeLibrary> RegisteredBackends()
    {
#if NETSTANDARD
        return Array.Empty<RuntimeLibrary>();
#else
        lock (RuntimeLifetime.Gate)
        {
            return shared?.registered.Keys.ToArray() ?? [];
        }
#endif
    }

    // Called with RuntimeLifetime.Gate held after all owners and native workers have drained.
    internal static void Unregister(RuntimeLibrary? backend)
    {
#if !NETSTANDARD
        if (shared == null)
        {
            return;
        }

        if (backend is RuntimeLibrary target)
        {
            // Both the portable and optimized CPU modules use the same registration key.
            var key = target == RuntimeLibrary.CpuNoAvx ? RuntimeLibrary.Cpu : target;
            if (key == RuntimeLibrary.Cpu && shared.registered.Keys.Any(k => k != RuntimeLibrary.Cpu))
            {
                throw new InvalidOperationException("Unload all accelerators before unloading the shared CPU backend.");
            }
            shared.UnregisterOne(key);
            return;
        }

        foreach (var key in shared.registered.Keys.OrderBy(key => key == RuntimeLibrary.Cpu).ToArray())
        {
            shared.UnregisterOne(key);
        }
#endif
    }

    internal static string? PackageDirectory
    {
        get
        {
#if !NETSTANDARD
            var platform = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : "osx";
            var rid = platform + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            foreach (var root in new[] { Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native"), AppContext.BaseDirectory })
            {
                if (File.Exists(Path.Combine(root, FileName("registry"))))
                {
                    return Path.TrimEndingDirectorySeparator(root);
                }
            }
#endif
            return null;
        }
    }

#if !NETSTANDARD
    private static DynamicRuntime? shared;
    private readonly string directory;
    private readonly bool packaged;
    private readonly Dictionary<RuntimeLibrary, IntPtr> registered = [];
    private readonly Dictionary<string, IntPtr> pins = [];
    private readonly IntPtr registry;
    private readonly LoadBackend load;
    private readonly UnloadBackend unload;
    private readonly DeviceCount count;
    private readonly GetDevice device;
    private readonly DeviceType type;
    private readonly DeviceRegistration registration;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr LoadBackend([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void UnloadBackend(IntPtr backend);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint DeviceCount();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetDevice(nuint index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeviceType(IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr DeviceRegistration(IntPtr device);

    private static string FileName(string component, bool module = false)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"wn-{component}.dll";
        }
        var extension = OperatingSystem.IsMacOS() && !module ? "dylib" : "so";
        return $"libwn-{component}.{extension}";
    }

    private DynamicRuntime(string root, bool packaged)
    {
        this.packaged = packaged;
        directory = root;
        // Never free ggml-base. Its terminate handler can outlive a FreeLibrary (#575).
        var core = NativeLibrary.Load(Path.Combine(root, FileName("base")));
        registry = NativeLibrary.Load(Path.Combine(root, FileName("registry")));
        load = Bind<LoadBackend>(registry, "ggml_backend_load");
        unload = Bind<UnloadBackend>(registry, "ggml_backend_unload");
        count = Bind<DeviceCount>(registry, "ggml_backend_dev_count");
        device = Bind<GetDevice>(registry, "ggml_backend_dev_get");
        type = Bind<DeviceType>(core, "ggml_backend_dev_type");
        registration = Bind<DeviceRegistration>(core, "ggml_backend_dev_backend_reg");
    }

    private static T Bind<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private void LoadEngine(WhisperModelFamily family)
    {
        if (family == WhisperModelFamily.Whisper && Whisper == null)
        {
            RuntimeLifetime.EnsureIdle();
            Whisper = new NativeLibraryWhisper(NativeLibrary.Load(Path.Combine(directory, FileName("whisper"))));
            LogProvider.InitializeLogging(Whisper);
        }
        if (family == WhisperModelFamily.Parakeet && Parakeet == null)
        {
            RuntimeLifetime.EnsureIdle();
            Parakeet = new NativeLibraryParakeet(NativeLibrary.Load(Path.Combine(directory, FileName("parakeet"))));
        }
    }

    private string? cpuModule;

    private void EnsureCpu(bool baseline)
    {
        if (cpuModule != null)
        {
            if (baseline && cpuModule != "cpu")
            {
                throw new InvalidOperationException($"Unload the active {cpuModule} backend before requesting CpuNoAvx.");
            }
            return;
        }

        List<string> failures = [];
        string[] modules = baseline ? ["cpu"] : CpuFeatures.DynamicCpuModules();
        foreach (var module in modules)
        {
            if (Register(RuntimeLibrary.Cpu, module, out var error) == IntPtr.Zero)
            {
                failures.Add(error);
                continue;
            }
            if (HasCpu())
            {
                cpuModule = module;
                return;
            }
            UnregisterOne(RuntimeLibrary.Cpu);
            failures.Add($"{module} did not register a CPU device.");
        }
        throw new DllNotFoundException($"The mandatory CPU backend is unavailable. {string.Join(" ", failures)}");
    }

    private RuntimeLibrary Resolve(IReadOnlyList<RuntimeLibrary> order, ref WhisperFactoryOptions options)
    {
        EnsureCpu(order.FirstOrDefault(r => r is RuntimeLibrary.Cpu or RuntimeLibrary.CpuNoAvx)
            == RuntimeLibrary.CpuNoAvx);

        List<string> failures = [];
        foreach (var candidate in order)
        {
            if (candidate is RuntimeLibrary.Cpu or RuntimeLibrary.CpuNoAvx)
            {
                options.UseGpu = false;
                return candidate;
            }
            var component = candidate switch
            {
                RuntimeLibrary.Cuda => "cuda13",
                RuntimeLibrary.Cuda12 => "cuda12",
                RuntimeLibrary.Vulkan => "vulkan",
                RuntimeLibrary.Metal => "metal",
                _ => null
            };
            if (component == null || !options.UseGpu)
            {
                failures.Add($"{candidate} cannot be used with this engine or GPU configuration.");
                continue;
            }

            if (candidate is RuntimeLibrary.Cuda or RuntimeLibrary.Cuda12 &&
                pins.ContainsKey(candidate == RuntimeLibrary.Cuda ? "cuda12" : "cuda13"))
            {
                failures.Add("A different CUDA major version is pinned.");
                continue;
            }

            var backend = Register(candidate, component, out var error);
            if (backend == IntPtr.Zero)
            {
                failures.Add(error);
                continue;
            }
            var index = GpuOrdinal(backend, options.GpuDevice);
            if (index >= 0)
            {
                options.GpuDevice = index;
                return candidate;
            }
            failures.Add($"{candidate} has no GPU at index {options.GpuDevice}.");
        }
        throw new NotSupportedException(string.Join(" ", failures));
    }

    private bool HasCpu()
    {
        for (nuint i = 0; i < count(); i++)
        {
            if (type(device(i)) == 0)
            {
                return true;
            }
        }
        return false;
    }

    // whisper.cpp and parakeet.cpp count only GPU and integrated GPU devices globally.
    private int GpuOrdinal(IntPtr backend, int localIndex)
    {
        var ordinal = 0;
        for (nuint i = 0; i < count(); i++)
        {
            var current = device(i);
            if (type(current) is not (1 or 2))
            {
                continue;
            }
            if (registration(current) == backend && localIndex-- == 0)
            {
                return ordinal;
            }
            ordinal++;
        }
        return -1;
    }

    private IntPtr Register(RuntimeLibrary key, string component, out string error)
    {
        error = "";
        if (registered.TryGetValue(key, out var backend))
        {
            return backend;
        }

        var path = Path.Combine(directory, FileName(component, module: true));
        // The split CUDA 12 package reassembles beneath runtimes/ even for RID-specific publish.
        if (packaged && key == RuntimeLibrary.Cuda12 && RuntimeInformation.ProcessArchitecture == Architecture.X64
            && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && !File.Exists(path))
        {
            var rid = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
            path = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", FileName(component, module: true));
        }
        if (!File.Exists(path))
        {
            error = $"Missing {key} backend at {path}.";
            return IntPtr.Zero;
        }
        RuntimeLifetime.EnsureIdle();

        // ggml_backend_unload removes devices and releases ggml's reference. Retain one
        // process-lifetime reference because drivers can still own native threads.
        if (!pins.ContainsKey(component))
        {
            if (!NativeLibrary.TryLoad(path, out var pin))
            {
                error = $"Could not load {path} or its dependencies.";
                return IntPtr.Zero;
            }
            pins.Add(component, pin);
        }
        backend = load(path);
        if (backend != IntPtr.Zero)
        {
            registered.Add(key, backend);
        }
        else
        {
            error = $"ggml rejected {path}. Check backend compatibility.";
        }
        return backend;
    }

    private void UnregisterOne(RuntimeLibrary key)
    {
        if (registered.TryGetValue(key, out var backend))
        {
            unload(backend);
            registered.Remove(key);
            if (key == RuntimeLibrary.Cpu)
            {
                cpuModule = null;
            }
        }
    }
#endif
}
