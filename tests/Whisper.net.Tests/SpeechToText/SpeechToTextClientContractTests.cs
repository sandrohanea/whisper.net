// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Microsoft.Extensions.AI;
using Xunit;

#pragma warning disable MEAI001 // Speech-to-text APIs are experimental.

namespace Whisper.net.Tests.SpeechToText;

public class SpeechToTextClientContractTests
{
    [Fact]
    public void GetService_ResolvesClientAndMetadataWithoutLoadingModel()
    {
        using ISpeechToTextClient client = new WhisperSpeechToTextClient(UnexpectedFactory, "tiny");

        Assert.Same(client, client.GetService<ISpeechToTextClient>());
        Assert.Same(client, client.GetService<WhisperSpeechToTextClient>());
        var metadata = Assert.IsType<SpeechToTextClientMetadata>(client.GetService<SpeechToTextClientMetadata>());
        Assert.Equal("Whisper.net", metadata.ProviderName);
        Assert.Equal("tiny", metadata.DefaultModelId);
        Assert.Null(client.GetService<WhisperFactory>());
        Assert.Null(client.GetService<ISpeechToTextClient>("other"));
        Assert.Null(client.GetService<SpeechToTextClientMetadata>("other"));
        Assert.Throws<ArgumentNullException>(() => client.GetService(null!));
    }

    [Fact]
    public void Metadata_ReportsFileNameOnlyAndLeavesUnknownModelUnset()
    {
        using var fileClient = new WhisperSpeechToTextClient(Path.Combine("private", "model.bin"));
        using var factoryClient = new WhisperSpeechToTextClient(UnexpectedFactory);

        Assert.Equal("model.bin", fileClient.GetService<SpeechToTextClientMetadata>()!.DefaultModelId);
        Assert.Null(factoryClient.GetService<SpeechToTextClientMetadata>()!.DefaultModelId);
    }

    [Fact]
    public async Task PreCancelledRequests_DoNotCreateFactory()
    {
        using var client = new WhisperSpeechToTextClient(UnexpectedFactory);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        var batch = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetTextAsync(Stream.Null, cancellationToken: token));
        await using var updates = client.GetStreamingTextAsync(Stream.Null).GetAsyncEnumerator(token);
        // On .NET Framework, AsTask() can discard the source token for a cancelled ValueTask.
        var streaming = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await updates.MoveNextAsync());

        Assert.Equal(token, batch.CancellationToken);
        Assert.Equal(token, streaming.CancellationToken);
    }

    [Theory]
    [InlineData(44100, null)]
    [InlineData(16000, "fr")]
    public async Task UnsupportedRequests_FailBeforeLoadingModel(int sampleRate, string? target)
    {
        using var client = new WhisperSpeechToTextClient(UnexpectedFactory);
        var options = new SpeechToTextOptions { SpeechSampleRate = sampleRate, TextLanguage = target };

        await Assert.ThrowsAsync<NotSupportedException>(() => client.GetTextAsync(Stream.Null, options));
        await using var updates = client.GetStreamingTextAsync(Stream.Null, options).GetAsyncEnumerator();
        await Assert.ThrowsAsync<NotSupportedException>(async () => await updates.MoveNextAsync());
    }

    [Theory]
    [InlineData("fr-FR", null, "fr", false)]
    [InlineData("fr", "fr-CA", "fr", false)]
    [InlineData("fr", "en", "fr", true)]
    [InlineData("ro", "EN-US", "ro", true)]
    [InlineData(null, "English", null, true)]
    public void LanguageSettings_TranslateOnlyWhenNeeded(string? source, string? target, string? language, bool translate)
    {
        var options = new SpeechToTextOptions { SpeechLanguage = source, TextLanguage = target };

        Assert.Equal((language, translate), options.GetLanguageSettings());
    }

    [Fact]
    public void LanguageSettings_HonorWhisperOverridesAndDetection()
    {
        var options = new SpeechToTextOptions { SpeechLanguage = "en", TextLanguage = "fr" }.WithWhisperLanguage("fr");
        Assert.Equal(("fr", false), options.GetLanguageSettings());

        options.WithLanguageDetection();
        Assert.Throws<NotSupportedException>(() => options.GetLanguageSettings());
        Assert.Equal(("auto", true), options.WithTranslate().GetLanguageSettings());
    }

    private static WhisperFactory UnexpectedFactory() => throw new InvalidOperationException("Model loading was unexpected.");
}
