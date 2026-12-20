// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Diagnostics;
using System.Runtime.InteropServices;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Wave;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: RuntimeBenchmarks legacy|dynamic Cpu|Metal|Pair <model>");
    return 1;
}

var legacy = args[0] == "legacy";
var pair = args[1] == "Pair";
var backend = pair ? RuntimeLibrary.Cpu : Enum.Parse<RuntimeLibrary>(args[1]);
using var stream = File.OpenRead("tests/TestData/kennedy.wav");
var audio = new WaveParser(stream).GetAvgSamples()[..(11 * 16000)];
var start = Stopwatch.GetTimestamp();
var first = Load(backend);
var cold = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
first.Dispose();
Console.WriteLine($"{RuntimeInformation.RuntimeIdentifier} {RuntimeInformation.FrameworkDescription} {args[0]} {args[1]}");
Console.WriteLine($"First factory {cold:F2} ms");
await Measure("Warm factory", () =>
{
    using var factory = Load(backend);
    return Task.CompletedTask;
});

using (var factory = Load(backend))
await using (var processor = factory.CreateBuilder().WithThreads(3).WithLanguage("en").Build())
{
    if (pair)
    {
        using var gpu = Load(RuntimeLibrary.Metal);
        await using var second = gpu.CreateBuilder().WithThreads(3).WithLanguage("en").Build();
        await Measure("Sequential pair", async () =>
        {
            await Run(processor);
            await Run(second);
        });
        await Measure("Concurrent pair", () => Task.WhenAll(Run(processor), Run(second)));
    }
    else
    {
        await Measure("Inference", () => Run(processor));
    }
}
if (!legacy)
{
    await Measure("Unregister and recreate", async () =>
    {
        await WhisperFactory.UnloadRuntimeAsync();
        using var factory = Load(backend);
    });
}
return 0;

WhisperFactory Load(RuntimeLibrary kind)
{
    if (legacy)
    {
        return WhisperFactory.FromPath(args[2], new WhisperFactoryOptions { UseGpu = kind != RuntimeLibrary.Cpu });
    }
    return WhisperFactory.WithRuntime(kind).FromPath(args[2]);
}

async Task Run(WhisperProcessor processor)
{
    var segments = 0;
    await foreach (var _ in processor.ProcessAsync(audio))
    {
        segments++;
    }
    if (segments == 0)
    {
        throw new InvalidOperationException("No segments");
    }
}

static async Task Measure(string name, Func<Task> run)
{
    await run();
    var samples = new double[11];
    for (var i = 0; i < samples.Length; i++)
    {
        var before = Stopwatch.GetTimestamp();
        await run();
        samples[i] = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
    }
    Array.Sort(samples);
    Console.WriteLine($"{name} median {samples[5]:F2} ms (min {samples[0]:F2}, max {samples[10]:F2}, n=11)");
}
