namespace AIEngineSpeechSynthesis.Audio;

public sealed class KokoroUpsampler24To48
{
    private float _previousSample;
    private bool _hasPreviousSample;

    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (output.Length < input.Length * 2)
            throw new ArgumentException("Output buffer is too small.", nameof(output));

        if (input.IsEmpty)
            return 0;

        var outputIndex = 0;

        if (_hasPreviousSample)
        {
            output[outputIndex++] = (_previousSample + input[0]) * 0.5f;
        }

        output[outputIndex++] = input[0];

        for (var i = 1; i < input.Length; i++)
        {
            output[outputIndex++] = (input[i - 1] + input[i]) * 0.5f;

            output[outputIndex++] = input[i];
        }

        _previousSample = input[^1];
        _hasPreviousSample = true;

        return outputIndex;
    }

    public int Complete(Span<float> output)
    {
        if (!_hasPreviousSample)
            return 0;

        if (output.IsEmpty)
            throw new ArgumentException("Output buffer is too small.", nameof(output));

        output[0] = _previousSample;

        Reset();

        return 1;
    }

    public void Reset()
    {
        _previousSample = 0;
        _hasPreviousSample = false;
    }
}