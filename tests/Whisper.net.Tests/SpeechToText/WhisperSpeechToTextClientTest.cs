// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Microsoft.Extensions.AI;
using Xunit;
using Xunit.Extensions.AssemblyFixture;

#pragma warning disable MEAI001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

namespace Whisper.net.Tests.SpeechToText;

public partial class WhisperSpeechToTextClientTest(TinyModelFixture model) : IAssemblyFixture<TinyModelFixture>
{
    [Fact]
    public async Task TestHappyFlowAsync()
    {
        var segments = new List<SegmentData>();
        var updatesEnumerated = new List<SpeechToTextResponseUpdate>();
        var progress = new List<int>();

        var encoderBegins = new List<EncoderBeginData>();
        using var factory = WhisperFactory.FromPath(model.ModelFile);

        var options = new SpeechToTextOptions()
                        .WithLanguage("en")
                        .WithEncoderBeginHandler((e) =>
                        {
                            encoderBegins.Add(e);
                            return true;
                        })
                        .WithProgressHandler(progress.Add)
                        .WithSegmentEventHandler(segments.Add);

        using var client = new WhisperSpeechToTextClient(() => factory, "tiny");

        using var fileReader = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        await foreach (var data in client.GetStreamingTextAsync(fileReader, options))
        {
            updatesEnumerated.Add(data);
        }

        Assert.Equal(segments, updatesEnumerated.Select(u => u.RawRepresentation));
        Assert.NotEmpty(segments);
        Assert.NotNull(updatesEnumerated[0].ResponseId);
        Assert.All(updatesEnumerated, update =>
        {
            Assert.Equal(updatesEnumerated[0].ResponseId, update.ResponseId);
            Assert.Equal("tiny", update.ModelId);
            Assert.Equal(SpeechToTextResponseUpdateKind.TextUpdated, update.Kind);
            var segment = Assert.IsType<SegmentData>(update.RawRepresentation);
            Assert.Equal(segment.Start, update.StartTime);
            Assert.Equal(segment.End, update.EndTime);
        });
        Assert.True(progress.SequenceEqual(progress.OrderBy(x => x)));
        Assert.True(progress.Count > 1);
        Assert.Single(encoderBegins);
        Assert.Contains(segments, segmentData => segmentData.Text.Contains("nation should commit"));
        Assert.Contains(updatesEnumerated, update => update.Text.Contains("nation should commit"));
    }

    [Fact]
    public async Task RawRepresentationFactory_ConfiguresEachRequestBeforeStandardOptions()
    {
        using var client = new WhisperSpeechToTextClient(model.ModelFile);
        var builders = new List<WhisperProcessorBuilder>();
        var options = new SpeechToTextOptions
        {
            SpeechLanguage = "en-US",
            SpeechSampleRate = 16000,
            RawRepresentationFactory = inner =>
            {
                Assert.Same(client, inner);
                return new Action<WhisperProcessorBuilder>(builder =>
                {
                    builders.Add(builder);
                    builder.WithLanguage("fr").WithSingleSegment();
                });
            }
        };

        using var input = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        var response = await client.GetTextAsync(input, options);
        var segment = Assert.Single(Assert.IsAssignableFrom<IEnumerable<SegmentData>>(response.RawRepresentation));
        Assert.Equal("en", segment.Language);
        Assert.Equal(segment.Text, response.Text);
        Assert.Equal(segment.Start, response.StartTime);
        Assert.Equal(segment.End, response.EndTime);
        Assert.Equal(Path.GetFileName(model.ModelFile), response.ModelId);
        Assert.True(input.CanRead);

        using var secondInput = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        var streamed = await client.GetStreamingTextAsync(secondInput, options).ToSpeechToTextResponseAsync();
        Assert.Equal(response.ModelId, streamed.ModelId);
        Assert.Equal(response.Text, streamed.Text);
        Assert.Equal(2, builders.Count);
        Assert.NotSame(builders[0], builders[1]);
    }

    [Fact]
    public async Task GetTextAsync_CancelledBySegmentHandler_DoesNotReturnPartialText()
    {
        using var client = new WhisperSpeechToTextClient(model.ModelFile);
        using var cancellation = new CancellationTokenSource();
        var options = new SpeechToTextOptions().WithSegmentEventHandler(_ => cancellation.Cancel());
        using var input = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetTextAsync(input, options, cancellation.Token));
    }

    [Fact]
    public async Task GetStreamingTextAsync_CancelledBySegmentHandler_DoesNotYieldPartialResults()
    {
        var segments = new List<SegmentData>();
        var segmentsEnumerated = new List<SpeechToTextResponseUpdate>();
        using var cts = new CancellationTokenSource();

        var encoderBegins = new List<EncoderBeginData>();
        using var factory = WhisperFactory.FromPath(model.ModelFile);

        var options = new SpeechToTextOptions()
            .WithLanguage("en")
            .WithEncoderBeginHandler((e) =>
            {
                encoderBegins.Add(e);
                return true;
            })
            .WithSegmentEventHandler(s =>
            {
                segments.Add(s);
                cts.Cancel();
            });

        using var client = new WhisperSpeechToTextClient(() => factory);
        using var fileReader = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var update in client.GetStreamingTextAsync(fileReader, options, cts.Token))
            {
                segmentsEnumerated.Add(update);
            }
        });

        Assert.Empty(segmentsEnumerated);
        Assert.Single(segments);
        Assert.Single(encoderBegins);
        Assert.Contains(segments, segmentData => segmentData.Text.Contains("nation should commit"));
    }

    [Fact]
    public async Task ProcessAsync_WhenJunkChunkExists_ProcessCorrectly()
    {
        var segments = new List<SpeechToTextResponseUpdate>();

        using var factory = WhisperFactory.FromPath(model.ModelFile);
        var options = new SpeechToTextOptions()
                        .WithLanguage("en");

        using var client = new WhisperSpeechToTextClient(() => factory);

        using var fileReader = await TestDataProvider.OpenFileStreamAsync("junkchunk16khz.wav");
        await foreach (var update in client.GetStreamingTextAsync(fileReader, options))
        {
            segments.Add(update);
        }

        Assert.True(segments.Count >= 1);
    }

    [Fact]
    public async Task ProcessAsync_WhenMultichannel_ProcessCorrectly()
    {
        var segments = new List<SpeechToTextResponseUpdate>();

        using var factory = WhisperFactory.FromPath(model.ModelFile);
        var options = new SpeechToTextOptions()
                        .WithLanguage("en");

        using var client = new WhisperSpeechToTextClient(() => factory);

        using var fileReader = await TestDataProvider.OpenFileStreamAsync("multichannel.wav");
        await foreach (var update in client.GetStreamingTextAsync(fileReader, options))
        {
            segments.Add(update);
        }

        Assert.True(segments.Count >= 1);
    }

    [Fact]
    public async Task GetStreamingTextAsync_CalledMultipleTimes_Serially_WillCompleteEverytime()
    {
        var updates1 = new List<SpeechToTextResponseUpdate>();
        var updates2 = new List<SpeechToTextResponseUpdate>();
        var updates3 = new List<SpeechToTextResponseUpdate>();

        using var client = new WhisperSpeechToTextClient(model.ModelFile);
        var options = new SpeechToTextOptions().WithLanguage("en");

        using var fileReader = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        await foreach (var update in client.GetStreamingTextAsync(fileReader, options))
        {
            updates1.Add(update);
        }

        using var fileReader2 = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        await foreach (var update in client.GetStreamingTextAsync(fileReader2, options))
        {
            updates2.Add(update);
        }

        using var fileReader3 = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        await foreach (var update in client.GetStreamingTextAsync(fileReader3, options))
        {
            updates3.Add(update);
        }

        Assert.True(updates1.SequenceEqual(updates2, new UpdateDataComparer()));
        Assert.True(updates2.SequenceEqual(updates3, new UpdateDataComparer()));
    }

    [Fact]
    public async Task GetTextAsync_CalledMultipleTimes_Serially_WillCompleteEverytime()
    {
        using var client = new WhisperSpeechToTextClient(model.ModelFile);
        var options = new SpeechToTextOptions().WithLanguage("en");

        using var fileReader1 = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        var result1 = await client.GetTextAsync(fileReader1, options);
        var segments1 = Assert.IsAssignableFrom<IEnumerable<SegmentData>>(result1.RawRepresentation);

        using var fileReader2 = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        var result2 = await client.GetTextAsync(fileReader2, options);
        var segments2 = Assert.IsAssignableFrom<IEnumerable<SegmentData>>(result2.RawRepresentation);

        using var fileReader3 = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");
        var result3 = await client.GetTextAsync(fileReader3, options);
        var segments3 = Assert.IsAssignableFrom<IEnumerable<SegmentData>>(result3.RawRepresentation);

        Assert.True(segments1.SequenceEqual(segments2, new SegmentDataComparer()));
        Assert.True(segments2.SequenceEqual(segments3, new SegmentDataComparer()));
    }

    private class UpdateDataComparer : IEqualityComparer<SpeechToTextResponseUpdate>
    {
        public bool Equals(SpeechToTextResponseUpdate? xUpdate, SpeechToTextResponseUpdate? yUpdate)
        {
            if (xUpdate == null || yUpdate == null)
            {
                return false;
            }

            var x = (yUpdate.RawRepresentation as SegmentData)!;
            var y = (yUpdate.RawRepresentation as SegmentData)!;

            return x.Text == y.Text && x.MinProbability == y.MinProbability && x.Probability == y.Probability && x.Start == y.Start && x.End == y.End; // Compare by relevant properties
        }

        public int GetHashCode(SpeechToTextResponseUpdate obj)
        {
            return obj.Text.GetHashCode();
        }
    }
}
