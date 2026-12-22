// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Whisper.net.Internals;
using Whisper.net.Internals.Native;
using Whisper.net.LibraryLoader;
using Whisper.net.Native;
using Whisper.net.SamplingStrategy;
using Whisper.net.Wave;

namespace Whisper.net;

/// <summary>
/// Represents a processor that can transcribe or translate audio input.
/// </summary>
public sealed class WhisperProcessor : IAsyncDisposable, IDisposable
{
    private const byte trueByte = 1;
    private const byte falseByte = 0;

    private readonly IntPtr currentWhisperContext;
    private readonly WhisperProcessorOptions options;
    private readonly INativeWhisper? nativeWhisper;
    private readonly INativeParakeet? nativeParakeet;
    private readonly List<GCHandle> gcHandles = [];
    private readonly SemaphoreSlim processingSemaphore;
#if !NETSTANDARD
    private readonly Lock languageLock = new();
#else
    private readonly object languageLock = new();
#endif
    private IntPtr? pendingLanguage;
    private bool hasPendingLanguage;
    private WhisperFullParams whisperParams;
    private ParakeetFullParams parakeetParams;
    private IntPtr? language;
    private IntPtr? initialPromptText;
    private IntPtr? suppressRegex;
    private Internals.Grammar.NativeGrammar? grammar;
    internal IDisposable? ModelLease { private get; set; }
    internal RuntimeLibrary? SelectedRuntime { private get; set; }
    private bool isDisposed;
    private int segmentIndex;

    internal WhisperProcessor(WhisperProcessorOptions options, INativeWhisper nativeWhisper)
    {
        this.options = options;
        this.nativeWhisper = nativeWhisper;

        currentWhisperContext = options.ContextHandle;
        try
        {
            whisperParams = GetWhisperParams();
        }
        catch
        {
            DisposeResources();
            throw;
        }
        processingSemaphore = new(1);
    }

    internal WhisperProcessor(WhisperProcessorOptions options, INativeParakeet nativeParakeet)
    {
        this.options = options;
        this.nativeParakeet = nativeParakeet;

        currentWhisperContext = options.ContextHandle;
        parakeetParams = GetParakeetParams();
        processingSemaphore = new(1);
    }

    /// <summary>
    /// Change the language that is used to process the audio input.
    /// </summary>
    /// <remarks>
    /// Changes made during processing, including from callbacks, apply to the next processing run.
    /// If multiple changes are requested, the last language is used.
    /// </remarks>
    /// <param name="newLanguage"></param>
    /// <exception cref="ObjectDisposedException">The processor has been disposed.</exception>
    public void ChangeLanguage(string? newLanguage)
    {
        lock (languageLock)
        {
            ThrowIfDisposed();
            ThrowIfParakeetLanguageOperation();

            var newLanguagePtr = string.IsNullOrEmpty(newLanguage)
                ? (IntPtr?)null
                : MarshalUtils.GetStringHGlobalPtr(newLanguage);

            if (newLanguagePtr.HasValue && newLanguagePtr.Value == IntPtr.Zero)
            {
                throw new ArgumentException("Invalid language, cannot convert to native string.", nameof(newLanguage));
            }

            if (!processingSemaphore.Wait(0))
            {
                MarshalUtils.TryReleaseStringHGlobal(pendingLanguage);
                pendingLanguage = newLanguagePtr;
                hasPendingLanguage = true;
                return;
            }

            try
            {
                SetLanguage(newLanguagePtr);
            }
            finally
            {
                processingSemaphore.Release();
            }
        }
    }

    private void SetLanguage(IntPtr? newLanguage)
    {
        var oldLanguage = language;
        language = newLanguage;
        whisperParams.Language = newLanguage ?? IntPtr.Zero;
        MarshalUtils.TryReleaseStringHGlobal(oldLanguage);
    }

    private void ReleaseProcessingSemaphore()
    {
        lock (languageLock)
        {
            if (hasPendingLanguage)
            {
                SetLanguage(pendingLanguage);
                pendingLanguage = null;
                hasPendingLanguage = false;
            }

            processingSemaphore.Release();
        }
    }

    /// <summary>
    /// For the given audio input, detects the most probable language.
    /// </summary>
    /// <param name="samples"></param>
    /// <returns></returns>
    public unsafe string? DetectLanguage(float[] samples)
    {
        var (language, _) = DetectLanguageWithProbability(samples.AsSpan());
        return language;
    }

    /// <summary>
    /// For the given audio input, detects the most probable language and also returns the probability of this language to be correct.
    /// </summary>
    /// <param name="samples"></param>
    /// <returns></returns>
    public (string? language, float probability) DetectLanguageWithProbability(float[] samples)
    {
        return DetectLanguageWithProbability(samples.AsSpan());
    }

    /// <summary>
    /// For the given audio input, detects the most probable language and also returns the probability of this language to be correct.
    /// The detection can be restricted to a set of candidate languages.
    /// </summary>
    /// <param name="samples"></param>
    /// <param name="candidateLanguages">If provided, only languages from this list are considered when selecting the result.</param>
    /// <returns></returns>
    public unsafe (string? language, float probability) DetectLanguageWithProbability(ReadOnlySpan<float> samples, params ReadOnlySpan<string> candidateLanguages)
    {
        if (!processingSemaphore.Wait(0))
        {
            throw new InvalidOperationException("Language detection requires an idle processor.");
        }
        try
        {
            ThrowIfDisposed();
            using var call = RuntimeLifetime.EnterCall();
            return DetectLanguageCore(samples, candidateLanguages);
        }
        finally
        {
            ReleaseProcessingSemaphore();
        }
    }

    private unsafe (string? language, float probability) DetectLanguageCore(ReadOnlySpan<float> samples, ReadOnlySpan<string> candidateLanguages)
    {
        ThrowIfParakeetLanguageOperation();
        var nativeWhisper = this.nativeWhisper!;
        var probs = new float[nativeWhisper.Whisper_Lang_Max_Id() + 1];

        fixed (float* pData = probs)
        {
            var state = GetNativeState();
            try
            {
                fixed (float* pSamples = samples)
                {
                    nativeWhisper.Whisper_PCM_To_Mel_With_State(currentWhisperContext, state, (IntPtr)pSamples, samples.Length, whisperParams.Threads);
                }

                var langId = nativeWhisper.Whisper_Lang_Auto_Detect_With_State(currentWhisperContext, state, 0, whisperParams.Threads, (IntPtr)pData);
                if (langId == -1)
                {
                    return (null, 0f);
                }

                var candidateLangId = TrySelectCandidateLanguageId(candidateLanguages, probs);
                var selectedLangId = candidateLangId ?? langId;

                var languagePtr = nativeWhisper.Whisper_Lang_Str(selectedLangId);
                var language = MarshalUtils.GetString(languagePtr);
                return (language, probs[selectedLangId]);
            }
            finally
            {
                nativeWhisper.Whisper_Free_State(state);
            }
        }
    }

    private int? TrySelectCandidateLanguageId(ReadOnlySpan<string> candidateLanguages, float[] probabilities)
    {
        var nativeWhisper = this.nativeWhisper!;
        if (candidateLanguages.IsEmpty)
        {
            return null;
        }

        var bestCandidateId = -1;
        var bestCandidateProbability = float.NegativeInfinity;

        foreach (var candidateLanguage in candidateLanguages)
        {
            if (string.IsNullOrWhiteSpace(candidateLanguage))
            {
                continue;
            }

            var languagePtr = MarshalUtils.GetStringHGlobalPtr(candidateLanguage);
            try
            {
                var candidateLangId = nativeWhisper.Whisper_Lang_Id(languagePtr);
                if (candidateLangId < 0 || candidateLangId >= probabilities.Length)
                {
                    continue;
                }

                var probability = probabilities[candidateLangId];
                if (probability > bestCandidateProbability)
                {
                    bestCandidateProbability = probability;
                    bestCandidateId = candidateLangId;
                }
            }
            finally
            {
                MarshalUtils.TryReleaseStringHGlobal(languagePtr);
            }
        }

        return bestCandidateId == -1 ? null : bestCandidateId;
    }

    /// <summary>
    /// Starts the synchronous processing.
    /// </summary>
    /// <param name="waveStream"></param>
    public void Process(Stream waveStream)
    {
        var waveParser = new WaveParser(waveStream);

        var samples = waveParser.GetAvgSamples();

        Process(samples);
    }

    /// <summary>
    /// Starts the synchronous processing.
    /// </summary>
    /// <param name="samples"></param>
    public void Process(float[] samples)
    {
        Process(samples.AsSpan());
    }

    /// <summary>
    /// Starts the synchronous processing.
    /// </summary>
    /// <param name="samples"></param>
    /// <exception cref="ObjectDisposedException"></exception>
    public unsafe void Process(ReadOnlySpan<float> samples)
    {
        ThrowIfDisposed();

        if (samples.IsEmpty)
        {
            return;
        }

        fixed (float* pData = samples)
        {
            processingSemaphore.Wait();
            using var call = RuntimeLifetime.EnterCall();
            var state = IntPtr.Zero;
            try
            {
                ThrowIfDisposed();
                segmentIndex = 0;
                state = GetNativeState();

                var processingContextHandle = CreateProcessingContext(
                    CancellationToken.None,
                    out var processingParams,
                    out var processingContext);
                try
                {
                    var result = options.ModelFamily == WhisperModelFamily.Parakeet
                        ? ProcessParakeet(state, (IntPtr)pData, samples.Length, processingContextHandle, processingContext)
                        : nativeWhisper!.Whisper_Full_With_State(currentWhisperContext, state, processingParams, (IntPtr)pData, samples.Length);
                    processingContext.ThrowIfHandlerFailed();
                    if (result != 0)
                    {
                        throw new WhisperProcessingException(result);
                    }
                }
                finally
                {
                    processingContextHandle.Free();
                }
            }
            finally
            {
                if (state != IntPtr.Zero)
                {
                    FreeNativeState(state);
                }

                ReleaseProcessingSemaphore();
            }
        }
    }

    /// <summary>
    /// Starts the asynchronous processing.
    /// </summary>
    /// <param name="waveStream"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async IAsyncEnumerable<SegmentData> ProcessAsync(Stream waveStream, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var waveParser = new WaveParser(waveStream);
        var samples = await waveParser.GetAvgSamplesAsync(cancellationToken);
        await foreach (var segmentData in ProcessAsync(samples, cancellationToken))
        {
            yield return segmentData;
        }
    }

    /// <summary>
    /// Starts the asynchronous processing.
    /// </summary>
    /// <param name="samples"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async IAsyncEnumerable<SegmentData> ProcessAsync(ReadOnlyMemory<float> samples, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var resetEvent = new AsyncAutoResetEvent();
        var buffer = new ConcurrentQueue<SegmentData>();

        void OnSegmentHandler(SegmentData segmentData)
        {
            buffer!.Enqueue(segmentData);
            resetEvent!.Set();
        }

        try
        {
            lock (options.OnSegmentEventHandlers)
            {
                options.OnSegmentEventHandlers.Add(OnSegmentHandler);
            }

            var processingTask = ProcessInternalAsync(samples, cancellationToken);
            _ = processingTask.ContinueWith(
                static (task, state) =>
                {
                    _ = task.Exception;
                    ((AsyncAutoResetEvent)state!).Set();
                },
                resetEvent,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            using var cancellationRegistration = cancellationToken.Register(
                static state => ((AsyncAutoResetEvent)state!).Set(),
                resetEvent);

            while (!processingTask.IsCompleted || !buffer.IsEmpty)
            {
                ThrowTaskCanceledIfCancellationRequested(cancellationToken);

                if (buffer.IsEmpty)
                {
                    await Task.WhenAny(processingTask, resetEvent.WaitAsync())
                        .ConfigureAwait(false);
                    ThrowTaskCanceledIfCancellationRequested(cancellationToken);
                }

                while (!buffer.IsEmpty && buffer.TryDequeue(out var segmentData))
                {
                    yield return segmentData;
                }
            }

            await processingTask.ConfigureAwait(false);
            ThrowTaskCanceledIfCancellationRequested(cancellationToken);

            while (buffer.TryDequeue(out var segmentData))
            {
                yield return segmentData;
            }
        }
        finally
        {
            lock (options.OnSegmentEventHandlers)
            {
                options.OnSegmentEventHandlers.Remove(OnSegmentHandler);
            }
        }
    }

    /// <summary>
    /// Starts the asynchronous processing.
    /// </summary>
    /// <param name="samples"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public IAsyncEnumerable<SegmentData> ProcessAsync(float[] samples, CancellationToken cancellationToken = default)
    {
        return ProcessAsync(samples.AsMemory(), cancellationToken);
    }

    /// <summary>
    /// Processes audio samples and invokes <paramref name="handler"/> for each recognized segment without
    /// allocating managed strings for segment or token text.
    /// </summary>
    /// <param name="samples">The 16 kHz mono audio samples to process.</param>
    /// <param name="handler">The synchronous handler invoked for each recognized segment.</param>
    /// <param name="cancellationToken">A token that can cancel processing.</param>
    /// <returns>A task that completes after processing and all handler invocations have completed.</returns>
    /// <remarks>
    /// The data supplied to <paramref name="handler"/> is borrowed from the native Whisper state and is valid
    /// only until the handler returns. Copy or decode any data that must be retained.
    /// </remarks>
    public Task ProcessWithUtf8HandlerAsync(
        ReadOnlyMemory<float> samples,
        Utf8SegmentHandler handler,
        CancellationToken cancellationToken = default)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        return ProcessInternalAsync(samples, cancellationToken, handler);
    }

    /// <summary>
    /// Processes audio samples synchronously and invokes <paramref name="handler"/> for each recognized segment
    /// without allocating managed strings for segment or token text.
    /// </summary>
    /// <param name="samples">The 16 kHz mono audio samples to process.</param>
    /// <param name="handler">The synchronous handler invoked for each recognized segment.</param>
    /// <param name="cancellationToken">A token that can cancel processing.</param>
    /// <remarks>
    /// The data supplied to <paramref name="handler"/> is borrowed from the native Whisper state and is valid
    /// only until the handler returns. Copy or decode any data that must be retained.
    /// </remarks>
    public unsafe void ProcessWithUtf8Handler(
        ReadOnlySpan<float> samples,
        Utf8SegmentHandler handler,
        CancellationToken cancellationToken = default)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        if (isDisposed)
        {
            throw new ObjectDisposedException("This processor has already been disposed.");
        }

        processingSemaphore.Wait(cancellationToken);
        using var call = RuntimeLifetime.EnterCall();
        var state = IntPtr.Zero;
        var processingContextHandle = default(GCHandle);

        try
        {
            ThrowIfDisposed();
            fixed (float* pData = samples)
            {
                segmentIndex = 0;
                state = GetNativeState();
                processingContextHandle = CreateProcessingContext(
                    cancellationToken,
                    out var processingParams,
                    out var processingContext,
                    handler);

                var result = options.ModelFamily == WhisperModelFamily.Parakeet
                    ? ProcessParakeet(state, (IntPtr)pData, samples.Length, processingContextHandle, processingContext)
                    : nativeWhisper!.Whisper_Full_With_State(
                        currentWhisperContext,
                        state,
                        processingParams,
                        (IntPtr)pData,
                        samples.Length);
                processingContext.ThrowIfHandlerFailed();
                if (result != 0)
                {
                    ThrowTaskCanceledIfCancellationRequested(cancellationToken);
                    throw new WhisperProcessingException(result);
                }

                ThrowTaskCanceledIfCancellationRequested(cancellationToken);
            }
        }
        finally
        {
            if (processingContextHandle.IsAllocated)
            {
                processingContextHandle.Free();
            }

            if (state != IntPtr.Zero)
            {
                FreeNativeState(state);
            }

            ReleaseProcessingSemaphore();
        }
    }

    /// <summary>
    /// Returns the strings in the given <paramref name="segmentData"/> to the string pool.
    /// </summary>
    /// <remarks>
    /// String pooling is obsolete. This method is retained temporarily for compatibility with custom string pools.
    /// </remarks>
    [Obsolete("String pooling is obsolete and will be removed in a future major version. Use ProcessWithUtf8HandlerAsync instead.")]
    public void Return(SegmentData segmentData)
    {
        options.StringPool?.ReturnString(segmentData.Text);
        foreach (var token in segmentData.Tokens)
        {
            options.StringPool?.ReturnString(token?.Text);
        }
    }

    public void Dispose()
    {
        if (!processingSemaphore.Wait(0))
        {
            throw new Exception("Cannot dispose while processing, please use DisposeAsync instead.");
        }

        try
        {
            lock (languageLock)
            {
                DisposeResources();
            }
        }
        finally
        {
            processingSemaphore.Release();
        }
    }

    private void DisposeResources()
    {
        MarshalUtils.TryReleaseStringHGlobal(pendingLanguage);
        pendingLanguage = null;
        hasPendingLanguage = false;
        MarshalUtils.TryReleaseStringHGlobal(language);
        language = null;
        whisperParams.Language = IntPtr.Zero;
        MarshalUtils.TryReleaseStringHGlobal(initialPromptText);
        initialPromptText = null;

        MarshalUtils.TryReleaseStringHGlobal(suppressRegex);
        suppressRegex = null;

        grammar?.Dispose();
        grammar = null;
        whisperParams.WhisperGrammarElement = IntPtr.Zero;
        whisperParams.NGrammarRules = UIntPtr.Zero;

        foreach (var gcHandle in gcHandles)
        {
            gcHandle.Free();
        }

        gcHandles.Clear();
        isDisposed = true;
        ModelLease?.Dispose();
        ModelLease = null;
    }

    private unsafe Task ProcessInternalAsync(
        ReadOnlyMemory<float> samples,
        CancellationToken cancellationToken,
        Utf8SegmentHandler? utf8SegmentHandler = null)
    {
        if (isDisposed)
        {
            throw new ObjectDisposedException("This processor has already been disposed.");
        }

        if (samples.IsEmpty)
        {
            return Task.CompletedTask;
        }

        return RuntimeLifetime.RunWorker(() =>
        {
            fixed (float* pData = samples.Span)
            {
                processingSemaphore.Wait(cancellationToken);
                var state = IntPtr.Zero;
                var processingContextHandle = default(GCHandle);

                try
                {
                    ThrowIfDisposed();
                    segmentIndex = 0;
                    state = GetNativeState();
                    processingContextHandle = CreateProcessingContext(
                        cancellationToken,
                        out var processingParams,
                        out var processingContext,
                        utf8SegmentHandler);

                    var result = options.ModelFamily == WhisperModelFamily.Parakeet
                        ? ProcessParakeet(state, (IntPtr)pData, samples.Length, processingContextHandle, processingContext)
                        : nativeWhisper!.Whisper_Full_With_State(currentWhisperContext, state, processingParams, (IntPtr)pData, samples.Length);
                    processingContext.ThrowIfHandlerFailed();
                    if (result != 0)
                    {
                        ThrowTaskCanceledIfCancellationRequested(cancellationToken);
                        throw new WhisperProcessingException(result);
                    }

                    ThrowTaskCanceledIfCancellationRequested(cancellationToken);
                }
                finally
                {
                    if (processingContextHandle.IsAllocated)
                    {
                        processingContextHandle.Free();
                    }

                    if (state != IntPtr.Zero)
                    {
                        FreeNativeState(state);
                    }

                    ReleaseProcessingSemaphore();
                }
            }
            return true;
        }, cancellationToken);
    }

    private IntPtr GetWhisperState()
    {
        var state = nativeWhisper!.Whisper_Init_State(currentWhisperContext);
        if (SelectedRuntime == RuntimeLibrary.OpenVino)
        {
            var modelPath = MarshalUtils.GetStringHGlobalPtr(options.OpenVinoModelPath);
            var device = MarshalUtils.GetStringHGlobalPtr(options.OpenVinoDevice);
            var cachePath = MarshalUtils.GetStringHGlobalPtr(options.OpenVinoCacheDir);

            try
            {
                nativeWhisper.Whisper_Ctx_Init_Openvino_Encoder_With_State(
                    options.ContextHandle,
                    state,
                    modelPath,
                    device,
                    cachePath);
            }
            finally
            {
                MarshalUtils.TryReleaseStringHGlobal(modelPath);
                MarshalUtils.TryReleaseStringHGlobal(device);
                MarshalUtils.TryReleaseStringHGlobal(cachePath);
            }
        }

        return state;
    }

    private IntPtr GetNativeState()
    {
        return options.ModelFamily == WhisperModelFamily.Parakeet
            ? nativeParakeet!.Parakeet_Init_State(currentWhisperContext)
            : GetWhisperState();
    }

    private void FreeNativeState(IntPtr state)
    {
        if (options.ModelFamily == WhisperModelFamily.Parakeet)
        {
            nativeParakeet!.Parakeet_Free_State(state);
        }
        else
        {
            nativeWhisper!.Whisper_Free_State(state);
        }
    }

    private int ProcessParakeet(
        IntPtr state,
        IntPtr samples,
        int sampleCount,
        GCHandle processingContextHandle,
        ProcessingContext processingContext)
    {
        var processingParams = parakeetParams;
        var processingContextPtr = GCHandle.ToIntPtr(processingContextHandle);
        processingParams.OnNewSegmentUserData = processingContextPtr;
        processingParams.OnEncoderBeginUserData = processingContextPtr;
        processingParams.OnAbortUserData = processingContextPtr;
        processingParams.OnProgressUserData = processingContextPtr;

        var result = nativeParakeet!.Parakeet_Full_With_State(
            currentWhisperContext,
            state,
            processingParams,
            samples,
            sampleCount);
        processingContext.ThrowIfHandlerFailed();
        return result;
    }

    private static void ThrowTaskCanceledIfCancellationRequested(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new TaskCanceledException();
        }
    }

    private WhisperFullParams GetWhisperParams()
    {
        var nativeWhisper = this.nativeWhisper!;
        var strategy = options.SamplingStrategy.GetNativeStrategy();
        var whisperParamsRef = nativeWhisper.Whisper_Full_Default_Params_By_Ref(strategy);
        var whisperParams = Marshal.PtrToStructure<WhisperFullParams>(whisperParamsRef);
        nativeWhisper.Whisper_Free_Params(whisperParamsRef);
        whisperParams.Strategy = strategy;

        if (options.Grammar is { } parsedGrammar)
        {
            grammar = new Internals.Grammar.NativeGrammar(parsedGrammar);
            grammar.Apply(ref whisperParams, parsedGrammar, options.GrammarPenalty);
        }

        if (options.Threads.HasValue)
        {
            whisperParams.Threads = options.Threads.Value;
        }

        if (options.MaxLastTextTokens.HasValue)
        {
            whisperParams.MaxLastTextTokens = options.MaxLastTextTokens.Value;
        }

        if (options.Offset.HasValue)
        {
            whisperParams.OffsetMs = (int)options.Offset.Value.TotalMilliseconds;
        }

        if (options.Duration.HasValue)
        {
            whisperParams.DurationMs = (int)options.Duration.Value.TotalMilliseconds;
        }

        if (options.Translate.HasValue)
        {
            whisperParams.Translate = options.Translate.Value ? trueByte : falseByte;
        }

        if (options.NoContext.HasValue)
        {
            whisperParams.NoContext = options.NoContext.Value ? trueByte : falseByte;
        }

        if (options.SingleSegment.HasValue)
        {
            whisperParams.SingleSegment = options.SingleSegment.Value ? trueByte : falseByte;
        }

        if (options.PrintSpecialTokens.HasValue)
        {
            whisperParams.PrintSpecialTokens = options.PrintSpecialTokens.Value ? trueByte : falseByte;
        }

        if (options.PrintProgress.HasValue)
        {
            whisperParams.PrintProgress = options.PrintProgress.Value ? trueByte : falseByte;
        }

        if (options.PrintResults.HasValue)
        {
            whisperParams.PrintResults = options.PrintResults.Value ? trueByte : falseByte;
        }

        if (options.UseTokenTimestamps.HasValue)
        {
            whisperParams.UseTokenTimestamps = options.UseTokenTimestamps.Value ? trueByte : falseByte;
        }

        if (options.TokenTimestampsThreshold.HasValue)
        {
            whisperParams.TokenTimestampsThreshold = options.TokenTimestampsThreshold.Value;
        }

        if (options.TokenTimestampsSumThreshold.HasValue)
        {
            whisperParams.TokenTimestampsSumThreshold = options.TokenTimestampsSumThreshold.Value;
        }

        if (options.MaxSegmentLength.HasValue)
        {
            whisperParams.MaxSegmentLength = options.MaxSegmentLength.Value;
        }

        if (options.SplitOnWord.HasValue)
        {
            whisperParams.SplitOnWord = options.SplitOnWord.Value ? trueByte : falseByte;
        }

        if (options.MaxTokensPerSegment.HasValue)
        {
            whisperParams.MaxTokensPerSegment = options.MaxTokensPerSegment.Value;
        }

        if (options.AudioContextSize.HasValue)
        {
            whisperParams.AudioContextSize = options.AudioContextSize.Value;
        }

        if (!string.IsNullOrEmpty(options.SuppressRegex))
        {
            suppressRegex = MarshalUtils.GetStringHGlobalPtr(options.SuppressRegex);
            whisperParams.SuppressRegex = suppressRegex.Value;
        }

        if (!string.IsNullOrEmpty(options.Prompt))
        {
            var tokenMaxLength = options.Prompt!.Length + 1;

            initialPromptText = MarshalUtils.GetStringHGlobalPtr(options.Prompt);

            whisperParams.InitialPrompt = initialPromptText.Value;
        }

        if (options.PromptTokens is { Length: > 0 } promptTokens)
        {
            // whisper.cpp uses prompt_tokens in place of initial_prompt when both are set; clear the text so only one is in play.
            var promptTokensHandle = GCHandle.Alloc(promptTokens, GCHandleType.Pinned);
            gcHandles.Add(promptTokensHandle);
            whisperParams.PromptTokens = promptTokensHandle.AddrOfPinnedObject();
            whisperParams.PromptNTokens = promptTokens.Length;
            whisperParams.InitialPrompt = IntPtr.Zero;
        }

        if (options.CarryInitialPrompt.HasValue)
        {
            whisperParams.CarryInitialPrompt = options.CarryInitialPrompt.Value ? trueByte : falseByte;
        }

        if (options.Language != null)
        {
            language = MarshalUtils.GetStringHGlobalPtr(options.Language);
            whisperParams.Language = language.Value;
        }

        if (options.SuppressBlank.HasValue)
        {
            whisperParams.SuppressBlank = options.SuppressBlank.Value ? trueByte : falseByte;
        }

        if (options.Temperature.HasValue)
        {
            whisperParams.Temperature = options.Temperature.Value;
        }

        if (options.MaxInitialTs.HasValue)
        {
            whisperParams.MaxInitialTs = options.MaxInitialTs.Value;
        }

        if (options.LengthPenalty.HasValue)
        {
            whisperParams.LengthPenalty = options.LengthPenalty.Value;
        }

        if (options.TemperatureInc.HasValue)
        {
            whisperParams.TemperatureInc = options.TemperatureInc.Value;
        }

        if (options.EntropyThreshold.HasValue)
        {
            whisperParams.EntropyThreshold = options.EntropyThreshold.Value;
        }

        if (options.LogProbThreshold.HasValue)
        {
            whisperParams.LogProbThreshold = options.LogProbThreshold.Value;
        }

        if (options.NoSpeechThreshold.HasValue)
        {
            whisperParams.NoSpeechThreshold = options.NoSpeechThreshold.Value;
        }

        if (options.SamplingStrategy is GreedySamplingStrategy greedySamplingStrategy)
        {
            if (greedySamplingStrategy.BestOf.HasValue)
            {
                whisperParams.WhisperParamGreedy.BestOf = greedySamplingStrategy.BestOf.Value;
            }
        }

        if (options.SamplingStrategy is BeamSearchSamplingStrategy beamSamplingStrategy)
        {
            if (beamSamplingStrategy.BeamSize.HasValue)
            {
                whisperParams.WhisperParamBeamSearch.BeamSize = beamSamplingStrategy.BeamSize.Value;
            }

            if (beamSamplingStrategy.Patience.HasValue)
            {
                whisperParams.WhisperParamBeamSearch.Patience = beamSamplingStrategy.Patience.Value;
            }
        }

#if NETSTANDARD
        // For netframework, we don't have `UnmanagedCallersOnlyAttribute` so we need to use a delegate wrapped with a GC handle
        var onNewSegmentDelegate = new WhisperNewSegmentCallback(OnNewSegmentStatic);
        var gcHandle = GCHandle.Alloc(onNewSegmentDelegate);
        gcHandles.Add(gcHandle);
        whisperParams.OnNewSegment = Marshal.GetFunctionPointerForDelegate(onNewSegmentDelegate);

        var onEncoderBeginDelegate = new WhisperEncoderBeginCallback(OnEncoderBeginStatic);
        gcHandle = GCHandle.Alloc(onEncoderBeginDelegate);
        gcHandles.Add(gcHandle);
        whisperParams.OnEncoderBegin = Marshal.GetFunctionPointerForDelegate(onEncoderBeginDelegate);

        var onWhisperAbortDelegate = new WhisperAbortCallback(OnWhisperAbortStatic);
        gcHandle = GCHandle.Alloc(onWhisperAbortDelegate);
        gcHandles.Add(gcHandle);
        whisperParams.OnAbort = Marshal.GetFunctionPointerForDelegate(onWhisperAbortDelegate);

        if (options.OnProgressHandlers.Count > 0)
        {
            var onProgressDelegate = new WhisperProgressCallback(OnProgressStatic);
            gcHandle = GCHandle.Alloc(onProgressDelegate);
            gcHandles.Add(gcHandle);
            whisperParams.OnProgressCallback = Marshal.GetFunctionPointerForDelegate(onProgressDelegate);
        }
#else
        unsafe
        {
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, IntPtr, void> onNewSegmentDelegate = &OnNewSegmentStatic;
            whisperParams.OnNewSegment = (IntPtr)onNewSegmentDelegate;

            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte> onEncoderBeginDelegate = &OnEncoderBeginStatic;
            whisperParams.OnEncoderBegin = (IntPtr)onEncoderBeginDelegate;

            delegate* unmanaged[Cdecl]<IntPtr, byte> onWhisperAbortDelegate = &OnWhisperAbortStatic;
            whisperParams.OnAbort = (IntPtr)onWhisperAbortDelegate;

            if (options.OnProgressHandlers.Count > 0)
            {
                delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, IntPtr, void> onProgressDelegate = &OnProgressStatic;
                whisperParams.OnProgressCallback = (IntPtr)onProgressDelegate;
            }
        }
#endif

        return whisperParams;
    }

    private ParakeetFullParams GetParakeetParams()
    {
        var paramsRef = nativeParakeet!.Parakeet_Full_Default_Params_By_Ref(ParakeetSamplingStrategy.Greedy);
        var parameters = Marshal.PtrToStructure<ParakeetFullParams>(paramsRef);
        nativeParakeet.Parakeet_Free_Params(paramsRef);

        if (options.Threads.HasValue)
        {
            parameters.Threads = options.Threads.Value;
        }
        if (options.Offset.HasValue)
        {
            parameters.OffsetMs = (int)options.Offset.Value.TotalMilliseconds;
        }
        if (options.Duration.HasValue)
        {
            parameters.DurationMs = (int)options.Duration.Value.TotalMilliseconds;
        }
        if (options.NoContext.HasValue)
        {
            parameters.NoContext = options.NoContext.Value ? trueByte : falseByte;
        }
        if (options.AudioContextSize.HasValue)
        {
            parameters.AudioContextSize = options.AudioContextSize.Value;
        }

#if NETSTANDARD
        var onNewSegmentDelegate = new ParakeetNewSegmentCallback(OnNewSegmentStatic);
        var gcHandle = GCHandle.Alloc(onNewSegmentDelegate);
        gcHandles.Add(gcHandle);
        parameters.OnNewSegment = Marshal.GetFunctionPointerForDelegate(onNewSegmentDelegate);

        var onEncoderBeginDelegate = new ParakeetEncoderBeginCallback(OnEncoderBeginStatic);
        gcHandle = GCHandle.Alloc(onEncoderBeginDelegate);
        gcHandles.Add(gcHandle);
        parameters.OnEncoderBegin = Marshal.GetFunctionPointerForDelegate(onEncoderBeginDelegate);

        var onAbortDelegate = new ParakeetAbortCallback(OnWhisperAbortStatic);
        gcHandle = GCHandle.Alloc(onAbortDelegate);
        gcHandles.Add(gcHandle);
        parameters.OnAbort = Marshal.GetFunctionPointerForDelegate(onAbortDelegate);

        if (options.OnProgressHandlers.Count > 0)
        {
            var onProgressDelegate = new ParakeetProgressCallback(OnProgressStatic);
            gcHandle = GCHandle.Alloc(onProgressDelegate);
            gcHandles.Add(gcHandle);
            parameters.OnProgress = Marshal.GetFunctionPointerForDelegate(onProgressDelegate);
        }
#else
        unsafe
        {
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, IntPtr, void> onNewSegmentDelegate = &OnNewSegmentStatic;
            parameters.OnNewSegment = (IntPtr)onNewSegmentDelegate;

            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte> onEncoderBeginDelegate = &OnEncoderBeginStatic;
            parameters.OnEncoderBegin = (IntPtr)onEncoderBeginDelegate;

            delegate* unmanaged[Cdecl]<IntPtr, byte> onAbortDelegate = &OnWhisperAbortStatic;
            parameters.OnAbort = (IntPtr)onAbortDelegate;

            if (options.OnProgressHandlers.Count > 0)
            {
                delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, IntPtr, void> onProgressDelegate = &OnProgressStatic;
                parameters.OnProgress = (IntPtr)onProgressDelegate;
            }
        }
#endif

        return parameters;
    }

    private GCHandle CreateProcessingContext(
        CancellationToken cancellationToken,
        out WhisperFullParams processingParams,
        out ProcessingContext processingContext,
        Utf8SegmentHandler? utf8SegmentHandler = null)
    {
        processingContext = new ProcessingContext(this, cancellationToken, utf8SegmentHandler);
        var processingContextHandle = GCHandle.Alloc(processingContext);
        var processingContextPtr = GCHandle.ToIntPtr(processingContextHandle);

        processingParams = whisperParams;
        processingParams.OnNewSegmentUserData = processingContextPtr;
        processingParams.OnEncoderBeginUserData = processingContextPtr;
        processingParams.OnAbortUserData = processingContextPtr;
        processingParams.OnProgressCallbackUserData = processingContextPtr;

        return processingContextHandle;
    }

    private static ProcessingContext GetProcessingContext(IntPtr userData)
    {
        if (userData == IntPtr.Zero)
        {
            throw new Exception("Couldn't find processing context for user data");
        }

        var handle = GCHandle.FromIntPtr(userData);
        return handle.Target as ProcessingContext
            ?? throw new Exception("Couldn't find processing context for user data");
    }

#if !NETSTANDARD
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
#endif
    private static byte OnWhisperAbortStatic(IntPtr userData)
    {
        var processingContext = GetProcessingContext(userData);
        var shouldCancel = processingContext.CancellationToken.IsCancellationRequested
            || processingContext.HandlerFailed
            || (processingContext.Processor.options.WhisperAbortEventHandler?.Invoke() ?? false);
        return shouldCancel ? trueByte : falseByte;
    }

#if !NETSTANDARD
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
#endif
    private static void OnNewSegmentStatic(IntPtr ctx, IntPtr state, int nNew, IntPtr userData)
    {
        var processingContext = GetProcessingContext(userData);
        if (processingContext.HandlerFailed)
        {
            return;
        }

        try
        {
            if (processingContext.Utf8SegmentHandler is null)
            {
                processingContext.Processor.OnNewSegment(state, processingContext.CancellationToken);
            }
            else
            {
                processingContext.Processor.OnNewUtf8Segment(
                    state,
                    processingContext.Utf8SegmentHandler,
                    processingContext.CancellationToken);
            }
        }
        catch (Exception exception)
        {
            processingContext.SetHandlerException(exception);
        }
    }

#if !NETSTANDARD
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
#endif
    private static byte OnEncoderBeginStatic(IntPtr ctx, IntPtr state, IntPtr userData)
    {
        var processingContext = GetProcessingContext(userData);
        return processingContext.Processor.OnEncoderBegin(processingContext.CancellationToken) ? trueByte : falseByte;
    }

#if !NETSTANDARD
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
#endif
    private static void OnProgressStatic(IntPtr ctx, IntPtr state, int progress, IntPtr userData)
    {
        var processingContext = GetProcessingContext(userData);
        processingContext.Processor.OnProgress(progress, processingContext.CancellationToken);
    }

    private void OnProgress(int progress, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        foreach (var handler in options.OnProgressHandlers)
        {
            handler?.Invoke(progress);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private bool OnEncoderBegin(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (options.OnEncoderBeginEventHandlers.Count == 0)
        {
            return true;
        }

        var encoderBeginArgs = new EncoderBeginData();
        foreach (var handler in options.OnEncoderBeginEventHandlers)
        {
            var shouldContinue = handler.Invoke(encoderBeginArgs);
            if (!shouldContinue)
            {
                return false;
            }
        }

        return true;
    }

    private void OnNewSegment(IntPtr state, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (options.ModelFamily == WhisperModelFamily.Parakeet)
        {
            OnNewParakeetSegment(state, cancellationToken);
            return;
        }

        var segments = nativeWhisper!.Whisper_Full_N_Segments_From_State(state);

        while (segmentIndex < segments)
        {
            var t1 = TimeSpan.FromMilliseconds(nativeWhisper.Whisper_Full_Get_Segment_T1_From_State(state, segmentIndex) * 10);
            var t0 = TimeSpan.FromMilliseconds(nativeWhisper.Whisper_Full_Get_Segment_T0_From_State(state, segmentIndex) * 10);
            var textAnsi = StringFromNativeUtf8(nativeWhisper.Whisper_Full_Get_Segment_Text_From_State(state, segmentIndex));

            float minimumProbability = 0;
            float maximumProbability = 0;
            double sumProbability = 0;
            var numberOfTokens = nativeWhisper.Whisper_Full_N_Tokens_From_State(state, segmentIndex);
            var languageId = nativeWhisper.Whisper_Full_Lang_Id_From_State(state);
            var language = MarshalUtils.GetString(nativeWhisper.Whisper_Lang_Str(languageId));
            var noSpeechProbability = nativeWhisper.Whisper_Full_Get_Segment_No_Speech_Prob_From_State(state, segmentIndex);

            var tokens = new WhisperToken[numberOfTokens];

            for (var tokenIndex = 0; tokenIndex < numberOfTokens; tokenIndex++)
            {
                var tokenData = nativeWhisper.Whisper_Full_Get_Token_Data_From_State(state, segmentIndex, tokenIndex);
                var text = StringFromNativeUtf8(nativeWhisper.Whisper_Full_Get_Token_Text_From_State(currentWhisperContext, state, segmentIndex, tokenIndex));

                tokens[tokenIndex] = new()
                {
                    Id = tokenData.id,
                    TimestampId = tokenData.tid,
                    DtwTimestamp = tokenData.t_dtw,
                    VoiceLen = tokenData.vlen,
                    Probability = tokenData.p,
                    ProbabilityLog = tokenData.plog,
                    TimestampProbability = tokenData.pt,
                    TimestampProbabilitySum = tokenData.ptsum,
                    Text = text,
                    Start = tokenData.t0,
                    End = tokenData.t1
                };

                if (options.ComputeProbabilities)
                {
                    var tokenProbability = nativeWhisper.Whisper_Full_Get_Token_P_From_State(state, segmentIndex, tokenIndex);
                    sumProbability += tokenProbability;
                    if (tokenIndex == 0)
                    {
                        minimumProbability = tokenProbability;
                        maximumProbability = tokenProbability;
                        continue;
                    }

                    if (tokenProbability < minimumProbability)
                    {
                        minimumProbability = tokenProbability;
                    }

                    if (tokenProbability > maximumProbability)
                    {
                        maximumProbability = tokenProbability;
                    }
                }
            }

            if (!string.IsNullOrEmpty(textAnsi))
            {
                var eventHandlerArgs = new SegmentData(
                    textAnsi!,
                    t0,
                    t1,
                    minimumProbability,
                    maximumProbability,
                    (float)(sumProbability / numberOfTokens),
                    noSpeechProbability,
                    language!,
                    tokens);

                OnSegmentEventHandler[] handlers;
                lock (options.OnSegmentEventHandlers)
                {
                    handlers = options.OnSegmentEventHandlers.ToArray();
                }

                foreach (var handler in handlers)
                {
                    handler?.Invoke(eventHandlerArgs);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }

            segmentIndex++;
        }
    }

    private void OnNewParakeetSegment(IntPtr state, CancellationToken cancellationToken)
    {
        var segments = nativeParakeet!.Parakeet_Full_N_Segments_From_State(state);
        while (segmentIndex < segments)
        {
            var t0 = TimeSpan.FromMilliseconds(
                nativeParakeet.Parakeet_Full_Get_Segment_T0_From_State(state, segmentIndex) * 10);
            var t1 = TimeSpan.FromMilliseconds(
                nativeParakeet.Parakeet_Full_Get_Segment_T1_From_State(state, segmentIndex) * 10);
            var text = StringFromNativeUtf8(
                nativeParakeet.Parakeet_Full_Get_Segment_Text_From_State(state, segmentIndex));
            var numberOfTokens = nativeParakeet.Parakeet_Full_N_Tokens_From_State(state, segmentIndex);
            var tokens = new WhisperToken[numberOfTokens];
            var minimumProbability = 0f;
            var maximumProbability = 0f;
            var sumProbability = 0d;

            for (var tokenIndex = 0; tokenIndex < numberOfTokens; tokenIndex++)
            {
                var tokenData = nativeParakeet.Parakeet_Full_Get_Token_Data_From_State(
                    state,
                    segmentIndex,
                    tokenIndex);
                tokens[tokenIndex] = new WhisperToken
                {
                    Id = tokenData.Id,
                    Probability = tokenData.Probability,
                    ProbabilityLog = tokenData.ProbabilityLog,
                    Text = StringFromNativeUtf8(
                        nativeParakeet.Parakeet_Full_Get_Token_Text_From_State(
                            currentWhisperContext,
                            state,
                            segmentIndex,
                            tokenIndex)),
                    Start = tokenData.Start,
                    End = tokenData.End
                };

                if (options.ComputeProbabilities)
                {
                    var probability = nativeParakeet.Parakeet_Full_Get_Token_P_From_State(
                        state,
                        segmentIndex,
                        tokenIndex);
                    sumProbability += probability;
                    if (tokenIndex == 0)
                    {
                        minimumProbability = probability;
                        maximumProbability = probability;
                    }
                    else
                    {
                        minimumProbability = Math.Min(minimumProbability, probability);
                        maximumProbability = Math.Max(maximumProbability, probability);
                    }
                }
            }

            if (!string.IsNullOrEmpty(text))
            {
                var segmentData = new SegmentData(
                    text!,
                    t0,
                    t1,
                    minimumProbability,
                    maximumProbability,
                    numberOfTokens == 0 ? 0f : (float)(sumProbability / numberOfTokens),
                    float.NaN,
                    string.Empty,
                    tokens);

                OnSegmentEventHandler[] handlers;
                lock (options.OnSegmentEventHandlers)
                {
                    handlers = options.OnSegmentEventHandlers.ToArray();
                }

                foreach (var handler in handlers)
                {
                    handler?.Invoke(segmentData);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }

            segmentIndex++;
        }
    }

    private void OnNewUtf8Segment(
        IntPtr state,
        Utf8SegmentHandler handler,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var segments = options.ModelFamily == WhisperModelFamily.Parakeet
            ? nativeParakeet!.Parakeet_Full_N_Segments_From_State(state)
            : nativeWhisper!.Whisper_Full_N_Segments_From_State(state);
        while (segmentIndex < segments)
        {
            var segment = options.ModelFamily == WhisperModelFamily.Parakeet
                ? new Utf8SegmentData(
                    currentWhisperContext,
                    state,
                    segmentIndex,
                    nativeParakeet!,
                    options.ComputeProbabilities)
                : new Utf8SegmentData(
                    currentWhisperContext,
                    state,
                    segmentIndex,
                    nativeWhisper!,
                    options.ComputeProbabilities);

            if (!segment.TextUtf8.IsEmpty)
            {
                handler(segment);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
            }

            segmentIndex++;
        }
    }

    private string? StringFromNativeUtf8(IntPtr nativeUtf8)
    {
        if (options.StringPool != null)
        {
            return options.StringPool.GetStringUtf8(nativeUtf8);
        }

        return MarshalUtils.GetString(nativeUtf8);
    }

    private void ThrowIfParakeetLanguageOperation()
    {
        if (options.ModelFamily == WhisperModelFamily.Parakeet)
        {
            throw new NotSupportedException("Language selection and detection are not supported by the Parakeet engine.");
        }
    }

    private void ThrowIfDisposed()
    {
        if (isDisposed)
        {
            throw new ObjectDisposedException("This processor has already been disposed.");
        }
    }

    /// <summary>
    /// Releases the resources used by this processor.
    /// </summary>
    /// <returns></returns>
    public async ValueTask DisposeAsync()
    {
        await processingSemaphore.WaitAsync();
        try
        {
            lock (languageLock)
            {
                DisposeResources();
            }
        }
        finally
        {
            processingSemaphore.Release();
        }
    }

    private sealed class ProcessingContext(
        WhisperProcessor processor,
        CancellationToken cancellationToken,
        Utf8SegmentHandler? utf8SegmentHandler)
    {
        private ExceptionDispatchInfo? handlerException;

        public WhisperProcessor Processor { get; } = processor;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public Utf8SegmentHandler? Utf8SegmentHandler { get; } = utf8SegmentHandler;

        public bool HandlerFailed => Volatile.Read(ref handlerException) is not null;

        public void SetHandlerException(Exception exception)
        {
            Interlocked.CompareExchange(
                ref handlerException,
                ExceptionDispatchInfo.Capture(exception),
                null);
        }

        public void ThrowIfHandlerFailed()
        {
            Volatile.Read(ref handlerException)?.Throw();
        }
    }
}
