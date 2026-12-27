using System.Text;

namespace C09.Server.Scoring;

/// <summary>
/// Kết quả phân tích file WAV đầu vào.
/// </summary>
public sealed record AudioData(
    float[] Samples,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    double DurationSeconds,
    float Rms,
    float Peak,
    float ClippingRatio);

/// <summary>
/// Đọc và kiểm tra file WAV PCM 16-bit little-endian, 16000 Hz, mono.
/// Hỗ trợ bỏ qua các chunk phụ (LIST, INFO, JUNK...) để tương thích với nhiều phần mềm ghi âm.
/// </summary>
public static class WavReader
{
    public static AudioData ReadAndValidate(string wavPath, ScoringOptions options)
    {
        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Không tìm thấy file âm thanh: {wavPath}");
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(wavPath);
        }
        catch (Exception ex)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "Không thể đọc file âm thanh.", ex);
        }

        return ParseAndValidate(bytes, options);
    }

    public static AudioData ParseAndValidate(byte[] bytes, ScoringOptions options)
    {
        if (bytes.Length < 44)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "File WAV quá nhỏ hoặc không hợp lệ.");
        }

        string riff = Encoding.ASCII.GetString(bytes, 0, 4);
        string wave = Encoding.ASCII.GetString(bytes, 8, 4);
        if (riff != "RIFF" || wave != "WAVE")
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "File không đúng định dạng RIFF/WAVE.");
        }

        int pos = 12;
        int audioFormat = -1;
        int channels = -1;
        int sampleRate = -1;
        int bitsPerSample = -1;
        int dataOffset = -1;
        int dataSize = -1;

        while (pos + 8 <= bytes.Length)
        {
            string chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
            int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
            pos += 8;

            if (chunkSize < 0 || pos + chunkSize > bytes.Length)
            {
                // Một số file stream ghi size không khớp, với data chunk cho phép lấy đến cuối file
                if (chunkId == "data" && pos < bytes.Length)
                {
                    dataOffset = pos;
                    dataSize = bytes.Length - pos;
                    break;
                }
                throw new ScoringException(ScoringErrorCodes.BadAudio, $"Chunk WAV '{chunkId}' bị hỏng.");
            }

            if (chunkId == "fmt ")
            {
                if (chunkSize < 16)
                {
                    throw new ScoringException(ScoringErrorCodes.BadAudio, "Header 'fmt ' của WAV không hợp lệ.");
                }
                audioFormat = BitConverter.ToUInt16(bytes, pos);
                channels = BitConverter.ToUInt16(bytes, pos + 2);
                sampleRate = BitConverter.ToInt32(bytes, pos + 4);
                bitsPerSample = BitConverter.ToUInt16(bytes, pos + 14);
            }
            else if (chunkId == "data")
            {
                dataOffset = pos;
                dataSize = chunkSize;
            }

            // WAV chunk luôn được pad lên số byte chẵn
            pos += chunkSize + (chunkSize & 1);
        }

        if (audioFormat != 1)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "Chỉ hỗ trợ định dạng WAV PCM không nén (audioFormat = 1).");
        }
        if (channels != options.ExpectedChannels)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Yêu cầu âm thanh mono ({options.ExpectedChannels} kênh), nhận được {channels} kênh.");
        }
        if (sampleRate != options.ExpectedSampleRate)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Yêu cầu tần số lấy mẫu {options.ExpectedSampleRate} Hz, nhận được {sampleRate} Hz.");
        }
        if (bitsPerSample != options.ExpectedBitsPerSample)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Yêu cầu {options.ExpectedBitsPerSample}-bit PCM, nhận được {bitsPerSample}-bit.");
        }
        if (dataOffset < 0 || dataSize <= 0)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "File WAV không có dữ liệu âm thanh (data chunk rỗng).");
        }

        int sampleCount = dataSize / 2;
        double duration = (double)sampleCount / sampleRate;
        if (duration < options.MinDurationSeconds)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Âm thanh quá ngắn ({duration:F2}s). Tối thiểu {options.MinDurationSeconds:F2}s.");
        }
        if (duration > options.MaxDurationSeconds)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, $"Âm thanh quá dài ({duration:F2}s). Tối đa {options.MaxDurationSeconds:F1}s.");
        }

        var samples = new float[sampleCount];
        double sumSq = 0.0;
        float peak = 0f;
        int clipped = 0;

        for (int i = 0; i < sampleCount; i++)
        {
            short s = BitConverter.ToInt16(bytes, dataOffset + i * 2);
            float f = s / 32768.0f;
            samples[i] = f;

            float abs = MathF.Abs(f);
            if (abs > peak) peak = abs;
            if (abs >= 0.99f) clipped++;
            sumSq += (double)f * f;
        }

        float rms = MathF.Sqrt((float)(sumSq / sampleCount));
        float clippingRatio = (float)clipped / sampleCount;

        if (rms < options.SilenceRmsThreshold)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "Không phát hiện giọng nói (âm thanh quá nhỏ hoặc chỉ có im lặng).");
        }

        if (clippingRatio > options.MaxClippingRatio)
        {
            throw new ScoringException(ScoringErrorCodes.BadAudio, "Âm thanh bị nhiễu hoặc vỡ tiếng quá nặng. Vui lòng đọc cách micro xa hơn.");
        }

        return new AudioData(samples, sampleRate, channels, bitsPerSample, duration, rms, peak, clippingRatio);
    }

    /// <summary>
    /// Chuẩn hóa waveform (zero-mean, unit-variance) theo chuẩn đầu vào của mô hình wav2vec2.
    /// </summary>
    public static float[] NormalizeForWav2Vec2(float[] samples)
    {
        if (samples.Length == 0) return Array.Empty<float>();

        double mean = 0.0;
        for (int i = 0; i < samples.Length; i++) mean += samples[i];
        mean /= samples.Length;

        double variance = 0.0;
        for (int i = 0; i < samples.Length; i++)
        {
            double diff = samples[i] - mean;
            variance += diff * diff;
        }
        variance /= samples.Length;

        double invStd = 1.0 / Math.Sqrt(variance + 1e-7);
        var normalized = new float[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            normalized[i] = (float)((samples[i] - mean) * invStd);
        }
        return normalized;
    }

    /// <summary>
    /// Tính năng lượng RMS theo từng khung (dùng để phát hiện khoảng lặng / lọc nhiễu / cắt đầu đuôi).
    /// </summary>
    public static float[] TrimSilence(float[] samples, int sampleRate, float threshold = 0.008f, int paddingMs = 120)
    {
        int frameLen = Math.Max(1, sampleRate / 100); // 10ms
        int padSamples = sampleRate * paddingMs / 1000;
        int start = 0;
        int end = samples.Length;

        for (int i = 0; i + frameLen <= samples.Length; i += frameLen)
        {
            if (ComputeFrameRms(samples, i, frameLen) >= threshold)
            {
                start = Math.Max(0, i - padSamples);
                break;
            }
        }

        for (int i = samples.Length - frameLen; i >= 0; i -= frameLen)
        {
            if (ComputeFrameRms(samples, i, frameLen) >= threshold)
            {
                end = Math.Min(samples.Length, i + frameLen + padSamples);
                break;
            }
        }

        if (end <= start) return samples;
        var trimmed = new float[end - start];
        Array.Copy(samples, start, trimmed, 0, trimmed.Length);
        return trimmed;
    }

    private static float ComputeFrameRms(float[] samples, int offset, int length)
    {
        double sum = 0.0;
        for (int i = 0; i < length; i++)
        {
            double v = samples[offset + i];
            sum += v * v;
        }
        return MathF.Sqrt((float)(sum / length));
    }
}
