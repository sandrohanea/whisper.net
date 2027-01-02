// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.LibraryLoader;
using Whisper.net.Wave;
using Xunit;

namespace Whisper.net.Tests;

// Run in a separate test host: these tests exercise process-wide state and never import legacy packages.
public class DynamicRuntimeTests
{
    private static string Model(string name) =>
        Path.Combine(Environment.GetEnvironmentVariable("WHISPER_TEST_MODEL_PATH")
            ?? throw new InvalidOperationException("Set WHISPER_TEST_MODEL_PATH to the downloaded test models."), name);

    private static string Tiny => Model("ggml-tiny-noquantization.bin");
    private static WhisperRuntime Cpu => WhisperFactory.WithRuntime(RuntimeLibrary.Cpu);

    private static Task Unload(bool selective, CancellationToken token = default) => selective
        ? WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu, token)
        : WhisperFactory.UnloadRuntimeAsync(token);

    private static async Task<float[]> Audio()
    {
        using var stream = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        return await new WaveParser(stream).GetAvgSamplesAsync();
    }

    private static async Task<string> Transcribe(WhisperFactory factory, float[] samples)
    {
        await using var processor = factory.CreateBuilder().WithThreads(3).Build();
        var text = "";
        await foreach (var segment in processor.ProcessAsync(samples))
        {
            text += segment.Text;
        }
        Assert.False(string.IsNullOrWhiteSpace(text));
        return text;
    }

    [Fact]
    public async Task SelectionIsImmutableAndIndependentOfMetadataAndDefaults()
    {
        var order = new[] { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };
        var unavailable = new WhisperFactoryOptions { GpuDevice = int.MaxValue };
        var runtime = WhisperFactory.WithRuntime(order);
        order[1] = RuntimeLibrary.OpenVino;
        Assert.Equal(99, WhisperFactory.GetSupportedLanguages().Count());
        using var first = WhisperFactory.FromPath(Tiny);
#pragma warning disable CS0618
        var loaded = RuntimeOptions.LoadedLibrary;
        using var second = runtime.FromPath(Tiny, unavailable);
        Assert.Equal(RuntimeLibrary.Cpu, second.SelectedRuntime);
        Assert.Equal(loaded, RuntimeOptions.LoadedLibrary);
#pragma warning restore CS0618
        Assert.Throws<NotSupportedException>(() => WhisperFactory.WithRuntime(RuntimeLibrary.Vulkan).FromPath(Tiny, unavailable));
        Assert.Throws<NotSupportedException>(() => WhisperFactory.WithRuntime(RuntimeLibrary.CoreML).FromPath(Tiny));
        Assert.Throws<ArgumentException>(() => WhisperFactory.WithRuntime());
        Assert.Throws<ArgumentOutOfRangeException>(() => WhisperFactory.WithRuntime((RuntimeLibrary)999));
        Assert.NotEmpty(await Transcribe(second, await Audio()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnloadWaitsForActiveWorkAndRejectsNewFactories(bool selective)
    {
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var samples = await Audio();
        using var factory = Cpu.FromPath(Tiny);
        var builder = factory.CreateBuilder().WithLanguage("en");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var resumed = false;
        await using var processor = builder.WithEncoderBeginHandler(_ =>
        {
            entered.TrySetResult(true);
            resumed = resume.Wait(TimeSpan.FromSeconds(30));
            // End the native call here so the unload deadline measures cleanup.
            // The reloaded factory below still runs a full transcription.
            return false;
        }).Build();
        var work = processor.ProcessWithUtf8HandlerAsync(samples, _ => { });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            factory.Dispose();
            Assert.Throws<ObjectDisposedException>(() => builder.Build());
            var dispose = processor.DisposeAsync().AsTask();
            var drain = Unload(selective);
            Assert.False(work.IsCompleted);
            Assert.False(dispose.IsCompleted);
            Assert.False(drain.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => Cpu.FromPath(Tiny));
            await Assert.ThrowsAsync<InvalidOperationException>(() => WhisperFactory.UnloadRuntimeAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu));
            resume.Set();
            await Task.WhenAll(work, dispose, drain).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(resumed, "The encoder callback timed out before the test released it.");
        }
        finally
        {
            resume.Set();
        }
        Assert.Empty(WhisperFactory.GetRegisteredBackends());
        using var next = Cpu.FromPath(Tiny);
        Assert.Contains(RuntimeLibrary.Cpu, WhisperFactory.GetRegisteredBackends());
        Assert.NotEmpty(await Transcribe(next, samples));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledDrainAllowsNewFactoriesAndDelayedInit(bool selective)
    {
        using var factory = Cpu.FromPath(Tiny, new() { DelayInitialization = true });
        using var cancellation = new CancellationTokenSource();
        var drain = Unload(selective, cancellation.Token);
        Assert.False(drain.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drain);
        Assert.Contains(RuntimeLibrary.Cpu, WhisperFactory.GetRegisteredBackends());
        using var stream = File.OpenRead(Tiny);
        using var next = Cpu.FromStream(stream, leaveOpen: true);
        Assert.NotEmpty(await Transcribe(factory, await Audio()));
    }

    [Fact]
    public async Task SelectiveUnloadValidatesTargetAndAllowsRepeatedRemoval()
    {
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        WhisperFactory.WithRuntime(RuntimeLibrary.CpuNoAvx).FromPath(Tiny).Dispose();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => WhisperFactory.UnloadBackendAsync((RuntimeLibrary)999));
        await Assert.ThrowsAsync<NotSupportedException>(() => WhisperFactory.UnloadBackendAsync(RuntimeLibrary.CoreML));

        await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Vulkan);
        Assert.Equal([RuntimeLibrary.Cpu], WhisperFactory.GetRegisteredBackends());
        await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.CpuNoAvx);
        Assert.Empty(WhisperFactory.GetRegisteredBackends());
        await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu);
        Assert.Empty(WhisperFactory.GetRegisteredBackends());
    }

    [GpuFact]
    public async Task UnloadAcceleratorWaitsForCpuOwnersAndPreservesCpu()
    {
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var target = Enum.Parse<RuntimeLibrary>(Environment.GetEnvironmentVariable("WHISPER_TEST_GPU")!);
        var gpu = WhisperFactory.WithRuntime(target);
        var samples = await Audio();
        using (var factory = gpu.FromPath(Tiny))
        {
            Assert.NotEmpty(await Transcribe(factory, samples));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WhisperFactory.UnloadBackendAsync(RuntimeLibrary.CpuNoAvx));
        Assert.Contains(target, WhisperFactory.GetRegisteredBackends());

        using var cpu = Cpu.FromPath(Tiny);
        await using var processor = cpu.CreateBuilder().Build();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var drain = WhisperFactory.UnloadBackendAsync(target, deadline.Token);
        Assert.False(drain.IsCompleted);
        cpu.Dispose();
        Assert.False(drain.IsCompleted);
        Assert.Contains(target, WhisperFactory.GetRegisteredBackends());
        await processor.DisposeAsync();
        await drain;

        Assert.Equal([RuntimeLibrary.Cpu], WhisperFactory.GetRegisteredBackends());
        using var retained = Cpu.FromPath(Tiny);
        Assert.NotEmpty(await Transcribe(retained, samples));
        using var reloaded = gpu.FromPath(Tiny);
        Assert.Contains(target, WhisperFactory.GetRegisteredBackends());
        Assert.NotEmpty(await Transcribe(reloaded, samples));
    }

    private sealed class GpuFactAttribute : FactAttribute
    {
        public GpuFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHISPER_TEST_GPU")))
            {
                Skip = "Set WHISPER_TEST_GPU to an available accelerator to test selective unload.";
            }
        }
    }

    [Fact]
    public async Task CustomBuildAndRepeatedUnload()
    {
        var custom = WhisperFactory.WithCustomRuntime(AppContext.BaseDirectory, RuntimeLibrary.Cpu);
        var samples = await Audio();
        var bytes = File.ReadAllBytes(Tiny);
        for (var i = 0; i < 3; i++)
        {
            using (var factory = custom.FromBuffer(bytes))
            {
                Assert.NotEmpty(await Transcribe(factory, samples));
            }
            await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Throws<WhisperModelLoadException>(() => custom.FromPath("missing-model.bin"));
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VadProcessorRetainsRuntime(bool selective)
    {
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        using var factory = WhisperVadFactory.FromPath(Model("ggml-silero-v6.3.0.bin"));
        var builder = factory.CreateBuilder();
        using var processor = builder.Build();
        factory.Dispose();
        Assert.Throws<ObjectDisposedException>(() => builder.Build());
        var drain = Unload(selective);
        Assert.False(drain.IsCompleted);
        processor.Dispose();
        await drain.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(WhisperFactory.GetRegisteredBackends());
    }

    [Fact]
    public async Task BothEnginesUseTheBestCpuModuleAndCanReturnToPortableAfterUnload()
    {
        await WhisperFactory.UnloadRuntimeAsync();
        var expected = CpuFeatures.DynamicCpuModules()[0];
        using (var factory = Cpu.FromPath(Tiny))
        {
            foreach (var family in new[] { WhisperModelFamily.Whisper, WhisperModelFamily.Parakeet })
            {
                var info = WhisperFactory.GetRuntimeInfo(family)!;
                Assert.Equal(expected != "cpu", info.Contains("AVX = 1"));
                Assert.Equal(expected is "avx2" or "avx512", info.Contains("AVX2 = 1"));
                Assert.Equal(expected == "avx512", info.Contains("AVX512 = 1"));
            }
            if (expected != "cpu")
            {
                Assert.Throws<InvalidOperationException>(() => WhisperFactory.WithRuntime(RuntimeLibrary.CpuNoAvx).FromPath(Tiny));
            }
        }

        await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu);
        using (var portable = WhisperFactory.WithRuntime(RuntimeLibrary.CpuNoAvx).FromPath(Tiny))
        {
            Assert.DoesNotContain("AVX = 1", WhisperFactory.GetRuntimeInfo());
        }
        await WhisperFactory.UnloadRuntimeAsync();
    }

    [Fact]
    public async Task BaselineCpuCanBeSelectedAfterUnload()
    {
        await WhisperFactory.UnloadRuntimeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        using var factory = WhisperFactory.WithRuntime(RuntimeLibrary.CpuNoAvx).FromPath(Tiny);
        Assert.Equal(RuntimeLibrary.CpuNoAvx, factory.SelectedRuntime);
        Assert.NotEmpty(await Transcribe(factory, await Audio()));
    }

    [Fact]
    public async Task BothEnginesShareCpu()
    {
        var samples = await Audio();
        using var whisper = Cpu.FromPath(Tiny);
        using var parakeet = Cpu.FromModelLoader(new WhisperFileModelLoader(Model("ggml-parakeet-tdt-0.6b-v3-q4_0.bin")),
            new() { ModelFamily = WhisperModelFamily.Parakeet });
        await Task.WhenAll(Transcribe(whisper, samples), Transcribe(parakeet, samples));
    }

    [Fact]
    public async Task ParallelTranscriptsMatchSequentialResults()
    {
        var samples = await Audio();
        var shorter = samples[..(7 * 16000)];
        var other = Environment.GetEnvironmentVariable("WHISPER_TEST_GPU") is string gpu
            ? Enum.Parse<RuntimeLibrary>(gpu) : RuntimeLibrary.Cpu;
        using var first = Cpu.FromPath(Tiny);
        using var second = WhisperFactory.WithRuntime(other).FromPath(Tiny);
        Assert.Equal(other, second.SelectedRuntime);
        var expected = new[] { await Transcribe(first, samples), await Transcribe(second, shorter) };
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(expected, await Task.WhenAll(Transcribe(first, samples), Transcribe(second, shorter)));
        }
    }
}
