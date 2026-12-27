using System.Text;
using System.Text.Json;
using C09.Server.Scoring;

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine("=== KIỂM THỬ MODULE C09.Server.Scoring ===\n");

int passed = 0;
int failed = 0;

void AssertTrue(bool condition, string name, string detail = "")
{
    if (condition)
    {
        Console.WriteLine($"[PASS] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        passed++;
    }
    else
    {
        Console.WriteLine($"[FAIL] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        failed++;
    }
}

void AssertThrowsBadAudio(Action action, string name)
{
    try
    {
        action();
        AssertTrue(false, name, "Không ném ScoringException như mong đợi");
    }
    catch (ScoringException ex) when (ex.Code == ScoringErrorCodes.BadAudio)
    {
        AssertTrue(true, name, $"Bắt đúng {ex.Code}: {ex.Message}");
    }
    catch (Exception ex)
    {
        AssertTrue(false, name, $"Sai exception: {ex.GetType().Name} - {ex.Message}");
    }
}

static byte[] CreateWav(int sampleRate, short channels, short bitsPerSample, double durationSec, Func<int, double> sampleGen)
{
    int sampleCount = (int)(sampleRate * durationSec);
    int bytesPerSample = bitsPerSample / 8;
    int dataSize = sampleCount * channels * bytesPerSample;

    using var ms = new MemoryStream();
    using var bw = new BinaryWriter(ms);

    bw.Write(Encoding.ASCII.GetBytes("RIFF"));
    bw.Write(36 + dataSize);
    bw.Write(Encoding.ASCII.GetBytes("WAVE"));
    bw.Write(Encoding.ASCII.GetBytes("fmt "));
    bw.Write(16);
    bw.Write((short)1); // PCM
    bw.Write(channels);
    bw.Write(sampleRate);
    bw.Write(sampleRate * channels * bytesPerSample);
    bw.Write((short)(channels * bytesPerSample));
    bw.Write(bitsPerSample);
    bw.Write(Encoding.ASCII.GetBytes("data"));
    bw.Write(dataSize);

    for (int i = 0; i < sampleCount; i++)
    {
        short val = (short)Math.Clamp(sampleGen(i) * 32767.0, short.MinValue, short.MaxValue);
        for (int c = 0; c < channels; c++)
        {
            bw.Write(val);
        }
    }

    return ms.ToArray();
}

var options = new ScoringOptions { AllowFallbackWithoutModel = true };
string tempDir = Path.Combine(Path.GetTempPath(), "c09_scoring_tests_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempDir);

try
{
    // 1. Tạo các file WAV kiểm thử
    string goodWav = Path.Combine(tempDir, "good_16k.wav");
    string silenceWav = Path.Combine(tempDir, "silence.wav");
    string wrongRateWav = Path.Combine(tempDir, "rate_8k.wav");
    string stereoWav = Path.Combine(tempDir, "stereo.wav");
    string clipWav = Path.Combine(tempDir, "clipping.wav");

    File.WriteAllBytes(goodWav, CreateWav(16000, 1, 16, 1.5, i => 0.35 * Math.Sin(2 * Math.PI * 300.0 * i / 16000.0)));
    File.WriteAllBytes(silenceWav, CreateWav(16000, 1, 16, 1.0, _ => 0.0));
    File.WriteAllBytes(wrongRateWav, CreateWav(8000, 1, 16, 1.0, i => 0.3 * Math.Sin(2 * Math.PI * 300.0 * i / 8000.0)));
    File.WriteAllBytes(stereoWav, CreateWav(16000, 2, 16, 1.0, i => 0.3 * Math.Sin(2 * Math.PI * 300.0 * i / 16000.0)));
    File.WriteAllBytes(clipWav, CreateWav(16000, 1, 16, 1.0, i => (i % 2 == 0) ? 1.0 : -1.0));

    // Test WavReader
    var audio = WavReader.ReadAndValidate(goodWav, options);
    AssertTrue(audio.SampleRate == 16000 && audio.Channels == 1 && audio.DurationSeconds > 1.4,
        "WavReader đọc file chuẩn 16kHz mono", $"duration={audio.DurationSeconds:F2}s, rms={audio.Rms:F3}");

    AssertThrowsBadAudio(() => WavReader.ReadAndValidate(silenceWav, options), "WavReader chặn file im lặng");
    AssertThrowsBadAudio(() => WavReader.ReadAndValidate(wrongRateWav, options), "WavReader chặn sai sample rate (8kHz)");
    AssertThrowsBadAudio(() => WavReader.ReadAndValidate(stereoWav, options), "WavReader chặn file stereo");
    AssertThrowsBadAudio(() => WavReader.ReadAndValidate(clipWav, options), "WavReader chặn file nhiễu/clipping nặng");

    // 2. Test TextToPhonemeConverter
    var g2p = new TextToPhonemeConverter();
    var converted = g2p.Convert("I think this cat.");
    AssertTrue(converted.Count == 4, "TextToPhonemeConverter tách đúng 4 từ", string.Join(" | ", converted.Select(w => $"{w.Word}:[{string.Join(" ", w.Phonemes)}]")));
    AssertTrue(converted[1].Phonemes.SequenceEqual(new[] { "TH", "IH", "NG", "K" }), "Tra đúng âm vị từ 'think'");
    AssertTrue(converted[2].Phonemes.SequenceEqual(new[] { "DH", "IH", "S" }), "Tra đúng âm vị từ 'this'");

    // 3. Test GopAligner: đọc đúng vs đọc cố tình sai
    var tokenToId = new Dictionary<string, int>
    {
        ["<pad>"] = 0,
        ["k"] = 1,
        ["æ"] = 2,
        ["t"] = 3,
        ["s"] = 4, // âm sai thay cho t
        ["θ"] = 5,
        ["ð"] = 6
    };
    var catWords = new List<WordPhonemes> { new("cat", new[] { "K", "AE", "T" }) };
    var aligner = new GopAligner(new ScoringOptions());

    // Log-probs mô phỏng đọc chuẩn "k æ t"
    float[,] goodLogProbs = new float[9, 7];
    for (int t = 0; t < 9; t++)
        for (int v = 0; v < 7; v++) goodLogProbs[t, v] = -6.0f;
    for (int t = 0; t < 3; t++) goodLogProbs[t, 1] = -0.05f; // k
    for (int t = 3; t < 6; t++) goodLogProbs[t, 2] = -0.05f; // æ
    for (int t = 6; t < 9; t++) goodLogProbs[t, 3] = -0.05f; // t

    var goodResult = aligner.AlignAndScore(goodLogProbs, catWords, tokenToId, blankId: 0);

    // Log-probs mô phỏng đọc cố tình sai âm cuối "k æ s"
    float[,] badLogProbs = new float[9, 7];
    for (int t = 0; t < 9; t++)
        for (int v = 0; v < 7; v++) badLogProbs[t, v] = -6.0f;
    for (int t = 0; t < 3; t++) badLogProbs[t, 1] = -0.05f; // k
    for (int t = 3; t < 6; t++) badLogProbs[t, 2] = -0.05f; // æ
    for (int t = 6; t < 9; t++) badLogProbs[t, 4] = -0.05f; // sai: đọc thành 's' thay vì 't'

    var badResult = aligner.AlignAndScore(badLogProbs, catWords, tokenToId, blankId: 0);

    int goodT = goodResult.Words[0].Phonemes[2].Score;
    int badT = badResult.Words[0].Phonemes[2].Score;

    AssertTrue(goodResult.Overall >= 80, "GOP đọc chuẩn đạt điểm good", $"overall={goodResult.Overall}");
    AssertTrue(goodResult.Words[0].Phonemes.All(p => p.Status == "good" && p.Tip == ""), "Âm vị good có tip rỗng");
    AssertTrue(badResult.Overall < goodResult.Overall && badT < 55,
        "GOP đọc cố tình sai có điểm thấp hơn rõ rệt",
        $"good_overall={goodResult.Overall} vs bad_overall={badResult.Overall}; âm T: {goodT} -> {badT}");
    AssertTrue(!string.IsNullOrEmpty(badResult.Words[0].Phonemes[2].Tip),
        "Âm vị sai trả về tip sửa phát âm tiếng Việt",
        badResult.Words[0].Phonemes[2].Tip);

    // 4. Test PronunciationScorer.ScoreToJson khớp giao kèo JSON
    using var scorer = new PronunciationScorer(options);
    string json = scorer.ScoreToJson(goodWav, "Hello world");
    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;
    AssertTrue(
        root.TryGetProperty("overall", out _) &&
        root.TryGetProperty("words", out var wordsEl) &&
        wordsEl.GetArrayLength() == 2 &&
        wordsEl[0].TryGetProperty("word", out _) &&
        wordsEl[0].TryGetProperty("score", out _) &&
        wordsEl[0].TryGetProperty("phonemes", out var phEl) &&
        phEl[0].TryGetProperty("ph", out _) &&
        phEl[0].TryGetProperty("score", out _) &&
        phEl[0].TryGetProperty("status", out _) &&
        phEl[0].TryGetProperty("tip", out _),
        "JSON trả về khớp 100% giao kèo nhóm",
        json[..Math.Min(json.Length, 140)] + "...");
}
finally
{
    if (Directory.Exists(tempDir))
    {
        Directory.Delete(tempDir, recursive: true);
    }
}

Console.WriteLine($"\n=== KẾT QUẢ: {passed} PASS, {failed} FAIL ===");
Environment.Exit(failed == 0 ? 0 : 1);
