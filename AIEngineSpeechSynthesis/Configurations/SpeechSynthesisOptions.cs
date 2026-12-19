namespace AIEngineSpeechSynthesis.Configuration;

public sealed class SpeechSynthesisOptions
{
    public const string SectionName = "SpeechSynthesis";
    public bool Enable { get; set; } = true;
    public string DefaultVoice { get; set; } = "en-us";
    public int InputSampleRate { get; set; } = 16_000;
    public int OutputSampleRate { get; set; } = 48_000;

    /// <summary>
    /// ONNX threads for Piper VITS synthesis. Keep at 1 on CPU hosts to eliminate ORT spin-waiting.
    /// </summary>
    public int NumThreads { get; set; } = 1;

    /// <summary>
    /// Speaking speed multiplier for Piper TTS (1.0 = model default, ~0.70 = natural conversational pace for lessac-low).
    /// </summary>
    public float SpeechSpeed { get; set; } = 0.70f;

    /// <summary>
    /// Pause scale between synthesized sentences (0.2 = default, 0.35 = slightly more natural breathing room).
    /// </summary>
    public float SilenceScale { get; set; } = 0.35f;

    /// <summary>
    /// Number of parallel synthesis workers.
    /// </summary>
    public int MaxWorkerInstance { get; set; } = 1;

    /// <summary>
    /// Maximum concurrent active TTS streaming turns before rejecting/shedding load.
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
    public int MaxClauseLength { get; set; } = 180;
}
