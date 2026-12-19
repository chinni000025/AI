namespace AIEngineSpeechRecognition.Configuration
{
    public class SpeechRecognitionOptions
    {
        public const string SectionName = "SpeechRecognition";
        public bool Enabled { get; set; } = true;
        public int InputSampleRate { get; set; } = 48000;
        public int TargetSampleRate { get; set; } = 16000;
        public int Channels { get; set; } = 1;
        public SherpaStreamingOptions Streaming { get; set; } = new();
    }

    public class SherpaStreamingOptions
    {
        /// <summary>
        /// Threads per ONNX session (Sherpa creates 3 sessions: encoder, decoder, joiner).
        /// Keep at 1 on CPU hosts to eliminate ORT busy spin-wait threads starving Kokoro TTS and the host.
        /// </summary>
        public int NumThreads { get; set; } = 1;

        public string Provider { get; set; } = "cpu";
        public string DecodingMethod { get; set; } = "greedy_search";

        /// <summary>Silence (seconds) before any speech is decoded before endpointing.</summary>
        public float Rule1MinTrailingSilence { get; set; } = 2.4f;

        /// <summary>Silence (seconds) after speech is decoded before finalizing the utterance.</summary>
        public float Rule2MinTrailingSilence { get; set; } = 0.9f;

        /// <summary>Maximum continuous utterance length (seconds) before forcing finalization.</summary>
        public float Rule3MinUtteranceLength { get; set; } = 25.0f;

        /// <summary>Minimum interval (ms) between emitting interim updates over SignalR.</summary>
        public int InterimMinEmitIntervalMilliseconds { get; set; } = 120;
    }
}