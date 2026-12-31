// Licensed under the MIT license: https://opensource.org/licenses/MIT

#if !NETFRAMEWORK && !ANDROID && !IOS && !MACCATALYST && !WHISPER_MAUI_TESTS
using System.Diagnostics;
#endif
using System.Runtime.InteropServices;
using Whisper.net.Internals;
using Whisper.net.Internals.Native;
using Whisper.net.Native;
using Xunit;

namespace Whisper.net.Tests;

public class LanguageDetectionTests
{
#if !NETFRAMEWORK && !ANDROID && !IOS && !MACCATALYST && !WHISPER_MAUI_TESTS
    [Fact]
    public async Task ChangeLanguage_DoubleFreeRegressions_InSubprocess()
    {
        const string subprocessVariable = "WHISPER_LANGUAGE_REGRESSION_SUBPROCESS";
        if (Environment.GetEnvironmentVariable(subprocessVariable) == "1")
        {
            for (var i = 0; i < 100; i++)
            {
                ChangeLanguage_WhenClearedThenDisposed_DoesNotDoubleFree();
                ChangeLanguage_WhenChangedThroughEmptyValue_ReplacesLanguage();
                ChangeLanguage_WhenClearedRepeatedly_IsSafe();
            }

            return;
        }

        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("vstest");
        startInfo.ArgumentList.Add(typeof(LanguageDetectionTests).Assembly.Location);
        startInfo.ArgumentList.Add(
            $"--TestCaseFilter:FullyQualifiedName={typeof(LanguageDetectionTests).FullName}.{nameof(ChangeLanguage_DoubleFreeRegressions_InSubprocess)}");
        var resultFile = Path.Combine(Path.GetTempPath(), $"whisper-language-regression-{Guid.NewGuid():N}.trx");
        startInfo.ArgumentList.Add($"--logger:trx;LogFileName={resultFile}");
        startInfo.Environment[subprocessVariable] = "1";

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the language regression subprocess.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }

            Assert.True(process.ExitCode == 0, $"Language regression subprocess failed.\n{await output}\n{await error}");
            var report = System.Xml.Linq.XDocument.Load(resultFile);
            var counters = report.Descendants(report.Root!.Name.Namespace + "Counters").Single();
            Assert.Equal("1", counters.Attribute("executed")?.Value);
            Assert.Equal("1", counters.Attribute("passed")?.Value);
        }
        finally
        {
            File.Delete(resultFile);
        }
    }
#endif

    [Fact]
    public void ChangeLanguage_WhenClearedThenDisposed_DoesNotDoubleFree()
    {
        using var native = CreateNative(votedLanguageId: 0, probabilities: [1f], languages: ["en"]);
        var processor = CreateProcessor(native);

        processor.ChangeLanguage("en");
        processor.ChangeLanguage(null);
        processor.Dispose();

        Assert.Throws<ObjectDisposedException>(() => processor.ChangeLanguage("ro"));
    }

    [Fact]
    public void ChangeLanguage_WhenChangedThroughEmptyValue_ReplacesLanguage()
    {
        using var native = CreateNative(votedLanguageId: 0, probabilities: [1f], languages: ["en"]);
        using var processor = CreateProcessor(native);

        processor.ChangeLanguage("en");
        AssertLanguage(processor, native, "en");
        processor.ChangeLanguage(string.Empty);
        AssertLanguage(processor, native, null);
        processor.ChangeLanguage("ro");
        AssertLanguage(processor, native, "ro");
    }

    [Fact]
    public void ChangeLanguage_WhenClearedRepeatedly_IsSafe()
    {
        using var native = CreateNative(votedLanguageId: 0, probabilities: [1f], languages: ["en"]);
        using var processor = CreateProcessor(native);

        processor.ChangeLanguage("en");
        processor.ChangeLanguage(null);
        processor.ChangeLanguage(string.Empty);
        processor.ChangeLanguage(null);
        AssertLanguage(processor, native, null);
    }

    [Fact]
    public void DetectLanguageWithProbability_WhenCandidatesProvided_SelectsBestCandidate()
    {
        using var native = CreateNative(votedLanguageId: 2, probabilities: [0.1f, 0.9f, 0.6f], languages: ["en", "fr", "ro"]);
        using var processor = CreateProcessor(native);

        var (language, probability) = processor.DetectLanguageWithProbability(new float[16], new[] { "fr", "en" });

        Assert.Equal("fr", language);
        Assert.Equal(0.9f, probability);
    }

    [Fact]
    public void DetectLanguageWithProbability_WhenCandidatesProvidedAsSpan_SelectsBestCandidate()
    {
        using var native = CreateNative(votedLanguageId: 2, probabilities: [0.1f, 0.9f, 0.6f], languages: ["en", "fr", "ro"]);
        using var processor = CreateProcessor(native);
        var candidates = new[] { "fr", "en" };

        var (language, probability) = processor.DetectLanguageWithProbability(new float[16], candidates.AsSpan());

        Assert.Equal("fr", language);
        Assert.Equal(0.9f, probability);
    }

    [Fact]
    public void DetectLanguageWithProbability_WhenNoCandidatesProvided_ReturnsNativeResult()
    {
        using var native = CreateNative(votedLanguageId: 2, probabilities: [0.1f, 0.9f, 0.6f], languages: ["en", "fr", "ro"]);
        using var processor = CreateProcessor(native);

        var (language, probability) = processor.DetectLanguageWithProbability(new float[16]);

        Assert.Equal("ro", language);
        Assert.Equal(0.6f, probability);
    }

    [Fact]
    public void DetectLanguageWithProbability_WhenCandidatesDontMatch_FallsBackToNativeResult()
    {
        using var native = CreateNative(votedLanguageId: 2, probabilities: [0.1f, 0.9f, 0.6f], languages: ["en", "fr", "ro"]);
        using var processor = CreateProcessor(native);

        var (language, probability) = processor.DetectLanguageWithProbability(new float[16], new[] { "de" });

        Assert.Equal("ro", language);
        Assert.Equal(0.6f, probability);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    [InlineData(-6)]
    [InlineData(-7)]
    public void DetectLanguageWithProbability_WhenNativeDetectionFails_ReturnsNoLanguage(int errorCode)
    {
        using var native = CreateNative(votedLanguageId: errorCode, probabilities: [0f, 0f], languages: ["en", "fr"]);
        using var processor = CreateProcessor(native);

        Assert.Equal((null, 0f), processor.DetectLanguageWithProbability([]));
        Assert.Equal((null, 0f), processor.DetectLanguageWithProbability([], "fr"));
    }

    private static WhisperProcessor CreateProcessor(INativeWhisper nativeWhisper)
    {
        var options = new WhisperProcessorOptions { ContextHandle = IntPtr.Zero };
        return new WhisperProcessor(options, nativeWhisper);
    }

    private static void AssertLanguage(WhisperProcessor processor, LanguageDetectionNativeWhisper native, string? expected)
    {
        native.Whisper_Full_With_State = (_, _, parameters, _, _) =>
        {
            Assert.Equal(expected, MarshalUtils.GetString(parameters.Language));
            return 0;
        };
        processor.Process(new float[1]);
    }

    private static LanguageDetectionNativeWhisper CreateNative(int votedLanguageId, float[] probabilities, string[] languages) =>
        new(votedLanguageId, probabilities, languages);

    private sealed class LanguageDetectionNativeWhisper : INativeWhisper
    {
        private readonly float[] probabilities;
        private readonly string[] languages;
        private readonly int votedLanguageId;
        private readonly Dictionary<string, int> languageIds;
        private readonly IntPtr[] languagePtrs;

        public LanguageDetectionNativeWhisper(int votedLanguageId, float[] probabilities, string[] languages)
        {
            this.votedLanguageId = votedLanguageId;
            this.probabilities = probabilities;
            this.languages = languages;
            languageIds = languages
                .Select((name, index) => (name, index))
                .ToDictionary(k => k.name, k => k.index, StringComparer.OrdinalIgnoreCase);
            languagePtrs = languages.Select(MarshalUtils.GetStringHGlobalPtr).ToArray();

            Whisper_Init_From_File_With_Params_No_State = (_, _) => IntPtr.Zero;
            Whisper_Init_From_Buffer_With_Params_No_State = (_, _, _) => IntPtr.Zero;
            Whisper_Init_With_Params_No_State = (ref WhisperModelLoader loader, WhisperContextParams parameters) => IntPtr.Zero;
            Whisper_Free = _ => { };
            Whisper_Free_Params = ptr => Marshal.FreeHGlobal(ptr);
            Whisper_Full_Default_Params_By_Ref = strategy =>
            {
                var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<WhisperFullParams>());
                var param = new WhisperFullParams { Strategy = strategy };
                Marshal.StructureToPtr(param, ptr, false);
                return ptr;
            };
            Whisper_Full_With_State = (_, _, _, _, _) => 0;
            Whisper_Full_N_Segments_From_State = _ => 0;
            Whisper_Full_Get_Segment_T0_From_State = (_, _) => 0;
            Whisper_Full_Get_Segment_T1_From_State = (_, _) => 0;
            Whisper_Full_Get_Segment_Text_From_State = (_, _) => IntPtr.Zero;
            Whisper_Full_N_Tokens_From_State = (_, _) => 0;
            Whisper_Full_Get_Token_P_From_State = (_, _, _) => 0;
            Whisper_Lang_Max_Id = () => probabilities.Length - 1;
            Whisper_Lang_Id = lang =>
            {
                var name = MarshalUtils.GetString(lang);
                return name is not null && languageIds.TryGetValue(name, out var id) ? id : -1;
            };
            Whisper_Lang_Auto_Detect_With_State = (_, _, _, _, langProbs) =>
            {
                Marshal.Copy(probabilities, 0, langProbs, probabilities.Length);
                return votedLanguageId;
            };
            Whisper_PCM_To_Mel_With_State = (_, _, _, _, _) => 0;
            Whisper_Lang_Str = langId =>
            {
                if (langId < 0 || langId >= languagePtrs.Length)
                {
                    return IntPtr.Zero;
                }

                return languagePtrs[langId];
            };
            Whisper_Init_State = _ => new IntPtr(1);
            Whisper_Free_State = _ => { };
            Whisper_Full_Lang_Id_From_State = _ => votedLanguageId;
            Whisper_Log_Set = (_, _) => { };
            Whisper_Ctx_Init_Openvino_Encoder_With_State = (_, _, _, _, _) => { };
            Whisper_Full_Get_Token_Data_From_State = (_, _, _) => default;
            Whisper_Full_Get_Token_Text_From_State = (_, _, _, _) => IntPtr.Zero;
            WhisperPrintSystemInfo = () => IntPtr.Zero;
            Whisper_Full_Get_Segment_No_Speech_Prob_From_State = (_, _) => 0;
            Whisper_Vad_Default_Params = () => default;
            Whisper_Vad_Default_Context_Params = () => default;
            Whisper_Vad_Init_From_File_With_Params = (_, _) => IntPtr.Zero;
            Whisper_Vad_Init_With_Params = (ref WhisperModelLoader loader, WhisperVadContextParams parameters) => IntPtr.Zero;
            Whisper_Vad_Detect_Speech = (_, _, _) => 0;
            Whisper_Vad_Detect_Speech_No_Reset = (_, _, _) => 0;
            Whisper_Vad_Reset_State = _ => { };
            Whisper_Vad_Segments_From_Probs = (_, _) => IntPtr.Zero;
            Whisper_Vad_Segments_N_Segments = _ => 0;
            Whisper_Vad_Segments_Get_Segment_T0 = (_, _) => 0;
            Whisper_Vad_Segments_Get_Segment_T1 = (_, _) => 0;
            Whisper_Vad_Free_Segments = _ => { };
            Whisper_Vad_Free = _ => { };
        }

        public INativeWhisper.whisper_init_from_file_with_params_no_state Whisper_Init_From_File_With_Params_No_State { get; }
        public INativeWhisper.whisper_init_from_buffer_with_params_no_state Whisper_Init_From_Buffer_With_Params_No_State { get; }
        public INativeWhisper.whisper_init_with_params_no_state Whisper_Init_With_Params_No_State { get; }
        public INativeWhisper.whisper_free Whisper_Free { get; }
        public INativeWhisper.whisper_free_params Whisper_Free_Params { get; }
        public INativeWhisper.whisper_full_default_params_by_ref Whisper_Full_Default_Params_By_Ref { get; }
        public INativeWhisper.whisper_full_with_state Whisper_Full_With_State { get; set; }
        public INativeWhisper.whisper_full_n_segments_from_state Whisper_Full_N_Segments_From_State { get; }
        public INativeWhisper.whisper_full_get_segment_t0_from_state Whisper_Full_Get_Segment_T0_From_State { get; }
        public INativeWhisper.whisper_full_get_segment_t1_from_state Whisper_Full_Get_Segment_T1_From_State { get; }
        public INativeWhisper.whisper_full_get_segment_text_from_state Whisper_Full_Get_Segment_Text_From_State { get; }
        public INativeWhisper.whisper_full_n_tokens_from_state Whisper_Full_N_Tokens_From_State { get; }
        public INativeWhisper.whisper_full_get_token_p_from_state Whisper_Full_Get_Token_P_From_State { get; }
        public INativeWhisper.whisper_lang_max_id Whisper_Lang_Max_Id { get; }
        public INativeWhisper.whisper_lang_id Whisper_Lang_Id { get; }
        public INativeWhisper.whisper_lang_auto_detect_with_state Whisper_Lang_Auto_Detect_With_State { get; }
        public INativeWhisper.whisper_pcm_to_mel_with_state Whisper_PCM_To_Mel_With_State { get; }
        public INativeWhisper.whisper_lang_str Whisper_Lang_Str { get; }
        public INativeWhisper.whisper_init_state Whisper_Init_State { get; }
        public INativeWhisper.whisper_free_state Whisper_Free_State { get; }
        public INativeWhisper.whisper_full_lang_id_from_state Whisper_Full_Lang_Id_From_State { get; }
        public INativeWhisper.whisper_log_set Whisper_Log_Set { get; }
        public INativeWhisper.whisper_ctx_init_openvino_encoder_with_state Whisper_Ctx_Init_Openvino_Encoder_With_State { get; }
        public INativeWhisper.whisper_full_get_token_data_from_state Whisper_Full_Get_Token_Data_From_State { get; }
        public INativeWhisper.whisper_full_get_token_text_from_state Whisper_Full_Get_Token_Text_From_State { get; }
        public INativeWhisper.whisper_print_system_info WhisperPrintSystemInfo { get; }
        public INativeWhisper.whisper_full_get_segment_no_speech_prob_from_state Whisper_Full_Get_Segment_No_Speech_Prob_From_State { get; }
        public INativeWhisper.whisper_vad_default_params Whisper_Vad_Default_Params { get; }
        public INativeWhisper.whisper_vad_default_context_params Whisper_Vad_Default_Context_Params { get; }
        public INativeWhisper.whisper_vad_init_from_file_with_params Whisper_Vad_Init_From_File_With_Params { get; }
        public INativeWhisper.whisper_vad_init_with_params Whisper_Vad_Init_With_Params { get; }
        public INativeWhisper.whisper_vad_detect_speech Whisper_Vad_Detect_Speech { get; }
        public INativeWhisper.whisper_vad_detect_speech_no_reset Whisper_Vad_Detect_Speech_No_Reset { get; }
        public INativeWhisper.whisper_vad_reset_state Whisper_Vad_Reset_State { get; }
        public INativeWhisper.whisper_vad_segments_from_probs Whisper_Vad_Segments_From_Probs { get; }
        public INativeWhisper.whisper_vad_segments_n_segments Whisper_Vad_Segments_N_Segments { get; }
        public INativeWhisper.whisper_vad_segments_get_segment_t0 Whisper_Vad_Segments_Get_Segment_T0 { get; }
        public INativeWhisper.whisper_vad_segments_get_segment_t1 Whisper_Vad_Segments_Get_Segment_T1 { get; }
        public INativeWhisper.whisper_vad_free_segments Whisper_Vad_Free_Segments { get; }
        public INativeWhisper.whisper_vad_free Whisper_Vad_Free { get; }

        public void Dispose()
        {
            foreach (var ptr in languagePtrs)
            {
                MarshalUtils.TryReleaseStringHGlobal(ptr);
            }
        }
    }
}
