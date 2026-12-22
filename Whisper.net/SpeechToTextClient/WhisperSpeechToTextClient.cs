// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

#pragma warning disable MEAI001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

namespace Whisper.net;

/// <summary>
/// Client for speech-to-text operations using Whisper or Parakeet models.
/// </summary>
/// <remarks>
/// Input must be a 16 kHz PCM WAV stream. Each client uses a single model.
/// <see cref="SpeechToTextOptions.RawRepresentationFactory"/> can return an
/// <see cref="Action{WhisperProcessorBuilder}"/> to configure each request's builder
/// before the explicit speech options are applied.
/// </remarks>
public sealed class WhisperSpeechToTextClient : ISpeechToTextClient
{
    private readonly Func<WhisperFactory> _buildFactoryFunc;
    private readonly SpeechToTextClientMetadata _metadata;
    private WhisperFactory? _factory;
    private readonly object _factoryLock = new();
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WhisperSpeechToTextClient"/> class.
    /// </summary>
    /// <param name="modelFileName">The path to the model file.</param>
    public WhisperSpeechToTextClient(string modelFileName)
        : this(modelFileName, WhisperFactoryOptions.Default)
    {
    }

    /// <summary>
    /// Creates a client for a model file and a specific engine configuration.
    /// Only the file name is reported as the model ID.
    /// </summary>
    public WhisperSpeechToTextClient(string modelFileName, WhisperFactoryOptions factoryOptions)
        : this(() => WhisperFactory.FromPath(modelFileName, factoryOptions), Path.GetFileName(modelFileName))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WhisperSpeechToTextClient"/> class with a factory builder function.
    /// </summary>
    /// <param name="buildFactoryFunc">A function that creates a WhisperFactory instance.</param>
    /// <exception cref="ArgumentNullException">Thrown when the factory builder is null.</exception>
    public WhisperSpeechToTextClient(Func<WhisperFactory> buildFactoryFunc)
        : this(buildFactoryFunc, null)
    {
    }

    /// <summary>
    /// Creates a client with a lazy factory and an optional model ID for responses and telemetry.
    /// </summary>
    public WhisperSpeechToTextClient(Func<WhisperFactory> buildFactoryFunc, string? modelId)
    {
        if (buildFactoryFunc is null)
        {
            throw new ArgumentNullException(nameof(buildFactoryFunc));
        }

        _buildFactoryFunc = buildFactoryFunc;
        _metadata = new SpeechToTextClientMetadata(providerName: "Whisper.net", defaultModelId: modelId);
    }

    /// <summary>
    /// Gets the WhisperFactory instance, creating it if it doesn't exist yet.
    /// </summary>
    /// <returns>The WhisperFactory instance.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the factory builder returns null.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the client has been disposed.</exception>
    private WhisperFactory GetFactory()
    {
        if (_factory is not null)
        {
            return _factory;
        }

        lock (_factoryLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(WhisperSpeechToTextClient));
            }

            if (_factory is not null)
            {
                return _factory;
            }

            _factory = _buildFactoryFunc();

            if (_factory is null)
            {
                throw new ArgumentNullException(nameof(_factory));
            }

            return _factory;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_factoryLock)
        {
            if (_disposed)
            {
                return;
            }

            _factory?.Dispose();
            _factory = null;
            _disposed = true;
        }
    }

    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType is null)
        {
            throw new ArgumentNullException(nameof(serviceType));
        }

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType == typeof(SpeechToTextClientMetadata))
        {
            return _metadata;
        }

        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SpeechToTextResponseUpdate> GetStreamingTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var responseId = Guid.NewGuid().ToString();
        await foreach (var segment in GetSegmentsAsync(audioSpeechStream, options, cancellationToken).ConfigureAwait(false))
        {
            yield return new SpeechToTextResponseUpdate(segment.Text)
            {
                ResponseId = responseId,
                ModelId = _metadata.DefaultModelId,
                Kind = SpeechToTextResponseUpdateKind.TextUpdated,
                RawRepresentation = segment,
                StartTime = segment.Start,
                EndTime = segment.End
            };
        }
    }

    /// <inheritdoc/>
    public async Task<SpeechToTextResponse> GetTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, CancellationToken cancellationToken = default)
    {
        var segments = new List<SegmentData>();
        var fullTranscription = new StringBuilder();
        await foreach (var segment in GetSegmentsAsync(audioSpeechStream, options, cancellationToken).ConfigureAwait(false))
        {
            segments.Add(segment);
            fullTranscription.Append(segment.Text);
        }

        return new SpeechToTextResponse(fullTranscription.ToString())
        {
            ResponseId = Guid.NewGuid().ToString(),
            ModelId = _metadata.DefaultModelId,
            StartTime = segments.FirstOrDefault()?.Start,
            EndTime = segments.LastOrDefault()?.End,
            RawRepresentation = segments
        };
    }

    private async IAsyncEnumerable<SegmentData> GetSegmentsAsync(Stream audioSpeechStream, SpeechToTextOptions? options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WhisperSpeechToTextClient));
        }

        if (audioSpeechStream is null)
        {
            throw new ArgumentNullException(nameof(audioSpeechStream));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (options?.SpeechSampleRate is int sampleRate && sampleRate != 16000)
        {
            throw new NotSupportedException("Only 16 kHz WAV input is supported.");
        }

        var languageSettings = options?.GetLanguageSettings() ?? default;
        var configure = options?.RawRepresentationFactory?.Invoke(this) as Action<WhisperProcessorBuilder>;
        var builder = GetFactory().CreateBuilder();
        configure?.Invoke(builder);
        options?.ApplyTo(builder, languageSettings);

        await using var processor = builder.Build();

        await foreach (var segment in processor.ProcessAsync(audioSpeechStream, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return segment;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}
