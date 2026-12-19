using AIEngineConnectivity.Synthesis;
using System.Text;

namespace AIEngineSpeechSynthesis.Streaming;

public sealed class TtsClauseSegmenter
{
    private readonly Guid _turnId;
    private readonly TtsMarkdownCleaner _markdownCleaner;
    private readonly int _maxChunkLength;
    private readonly StringBuilder _buffer = new();

    public TtsClauseSegmenter(Guid turnId, TtsMarkdownCleaner ttsMarkdownCleaner, int maxChunkLength = 240)
    {
        _turnId = turnId;
        _markdownCleaner = ttsMarkdownCleaner;
        _maxChunkLength = Math.Clamp(maxChunkLength, 80, 1000);
    }

    public IReadOnlyList<TtsTextChunk> Append(string fragment)
    {
        var result = new List<TtsTextChunk>();
        if (string.IsNullOrEmpty(fragment))
            return result;

        _buffer.Append(fragment);
        ExtractReadyChunks(result, flush: false);
        return result;
    }

    public IReadOnlyList<TtsTextChunk> Complete()
    {
        var result = new List<TtsTextChunk>();
        ExtractReadyChunks(result, flush: true);
        return result;
    }

    private void ExtractReadyChunks(List<TtsTextChunk> result, bool flush)
    {
        while (_buffer.Length > 0)
        {
            int boundary = FindSentenceBoundaryOutsideCode();

            if (boundary < 0 && _buffer.Length >= _maxChunkLength)
            {
                if (!IsInsideFencedCode(_maxChunkLength - 1))
                {
                    boundary = FindLastWhitespace(_maxChunkLength);
                    if (boundary >= 0 && IsInsideFencedCode(boundary))
                    {
                        boundary = -1;
                    }

                    if (boundary < 0)
                    {
                        boundary = _maxChunkLength - 1;
                    }
                }
            }

            if (boundary < 0 && !flush)
                break;

            int length = boundary >= 0 ? boundary + 1 : _buffer.Length;
            string rawText = _buffer.ToString(0, length);
            _buffer.Remove(0, length);

            string cleanText = _markdownCleaner.Clean(rawText);
            if (!string.IsNullOrWhiteSpace(cleanText))
            {
                result.Add(new TtsTextChunk(_turnId, cleanText));
            }
        }
    }

    private int FindSentenceBoundaryOutsideCode()
    {
        bool insideCode = false;
        char fenceChar = '\0';
        int lineStart = 0;

        for (int i = 0; i < _buffer.Length; i++)
        {
            if (_buffer[i] == '\n')
            {
                UpdateFenceState(lineStart, i, ref insideCode, ref fenceChar);
                lineStart = i + 1;
                if (!insideCode)
                    return i;
                continue;
            }

            if (insideCode)
                continue;

            char current = _buffer[i];
            if (current is not ('.' or '?' or '!'))
                continue;

            if (current == '.')
            {
                // Keep decimals (3.14) intact
                if (i > 0 && i + 1 < _buffer.Length && char.IsDigit(_buffer[i - 1]) && char.IsDigit(_buffer[i + 1]))
                    continue;

                // Keep ordered list prefixes at line start (e.g. "1. Item") intact so "1." is not split alone
                if (IsOrderedListMarker(i))
                    continue;
            }

            if (i + 1 < _buffer.Length && !char.IsWhiteSpace(_buffer[i + 1]))
                continue;

            return i;
        }
        return -1;
    }

    private void UpdateFenceState(int lineStart, int lineEnd, ref bool insideCode, ref char fenceChar)
    {
        int idx = lineStart;
        while (idx < lineEnd && (_buffer[idx] == ' ' || _buffer[idx] == '\t'))
            idx++;

        if (idx + 2 >= lineEnd)
            return;

        char c0 = _buffer[idx];
        if ((c0 == '`' || c0 == '~') && _buffer[idx + 1] == c0 && _buffer[idx + 2] == c0)
        {
            if (!insideCode)
            {
                insideCode = true;
                fenceChar = c0;
            }
            else if (c0 == fenceChar)
            {
                insideCode = false;
                fenceChar = '\0';
            }
        }
    }

    private bool IsOrderedListMarker(int dotIndex)
    {
        if (dotIndex <= 0)
            return false;

        int j = dotIndex - 1;
        bool hasDigit = false;
        while (j >= 0 && char.IsDigit(_buffer[j]))
        {
            hasDigit = true;
            j--;
        }

        if (!hasDigit)
            return false;

        while (j >= 0 && (_buffer[j] == ' ' || _buffer[j] == '\t'))
            j--;

        return j < 0 || _buffer[j] == '\n' || _buffer[j] == '\r';
    }

    private int FindLastWhitespace(int maxLength)
    {
        int limit = Math.Min(maxLength, _buffer.Length);
        for (int i = limit - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(_buffer[i]))
                return i;
        }
        return -1;
    }

    private bool IsInsideFencedCode(int endIndex)
    {
        bool insideCode = false;
        char fenceChar = '\0';
        int lineStart = 0;

        for (int i = 0; i <= endIndex; i++)
        {
            if (i != endIndex && _buffer[i] != '\n')
                continue;

            int lineEnd = _buffer[i] == '\n' ? i : i + 1;
            int idx = lineStart;
            while (idx < lineEnd && (_buffer[idx] == ' ' || _buffer[idx] == '\t'))
                idx++;

            if (idx + 2 < lineEnd)
            {
                char c0 = _buffer[idx];
                if ((c0 == '`' || c0 == '~') && _buffer[idx + 1] == c0 && _buffer[idx + 2] == c0)
                {
                    if (!insideCode)
                    {
                        insideCode = true;
                        fenceChar = c0;
                    }
                    else if (c0 == fenceChar)
                    {
                        insideCode = false;
                        fenceChar = '\0';
                    }
                }
            }

            lineStart = i + 1;
        }

        return insideCode;
    }
}