namespace AIEngineSpeechSynthesis.Configuration;

public sealed class SpeechSynthesisOptions
{
    public const string SectionName = "SpeechSynthesis";
    public bool Enable { get; set; } = true;
    public string DefaultVoice { get; set; } = "af_heart";
    public int InputSampleRate { get; set; } = 24_000;
    public int OutputSampleRate { get; set; } = 48_000;

    /// <summary>
    /// Number of parallel KokoroWavSynthesizer ONNX workers.
    /// Keep bounded (1-2 on CPU hosts; each model instance uses ~150-320MB RAM).
    /// </summary>
    public int MaxWorkerInstance { get; set; } = Math.Clamp(Environment.ProcessorCount / 4, 1, 2);

    /// <summary>
    ///  Maximum concurrent active TTS streaming turns before rejecting/shedding load.
    /// </summary>
    public int MaxConcurrentSessions { get; set; } = 64;
    /// <summary>
    /// Maximum wait to acquire an active session slot (ms) before failing fast under overload.
    /// </summary>
    public int SessionAcquireTimeoutMilliseconds { get; set; } = 3000;

    /// <summary>
    /// Hard timeout for synthesizing a single clause to prevent wedged worker exhaustion.
    /// </summary>
    public int ClauseSynthesisTimeoutSeconds { get; set; } = 30;
    public int TextChannelCapacity { get; set; } = 64;
    public int AudioChannelCapacity { get; set; } = 256;
    public int MaxClauseLength { get; set; } = 240;
}