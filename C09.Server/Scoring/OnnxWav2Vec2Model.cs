using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace C09.Server.Scoring;

/// <summary>
/// Wrapper nạp mô hình wav2vec2 phoneme định dạng ONNX đúng một lần duy nhất (singleton / thread-safe)
/// và chạy inference trả về ma trận log-probabilities [T, V].
/// </summary>
public sealed class OnnxWav2Vec2Model : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private bool _disposed;

    public IReadOnlyDictionary<string, int> TokenToId { get; }
    public int BlankId { get; }

    public OnnxWav2Vec2Model(string modelPath, string vocabPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException($"Không tìm thấy file model ONNX: {modelPath}");
        }
        if (!File.Exists(vocabPath))
        {
            throw new FileNotFoundException($"Không tìm thấy file vocab.json: {vocabPath}");
        }

        var sessionOptions = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };

        _session = new InferenceSession(modelPath, sessionOptions);
        _inputName = _session.InputMetadata.Keys.First();
        _outputName = _session.OutputMetadata.Keys.First();

        TokenToId = LoadVocab(vocabPath, out int blankId);
        BlankId = blankId;
    }

    /// <summary>
    /// Chạy suy luận wav2vec2 trên waveform đã chuẩn hóa (zero-mean, unit-variance) ở 16 kHz.
    /// Trả về ma trận log-probabilities [T, V] sau khi áp dụng log_softmax theo chiều V.
    /// </summary>
    public float[,] ComputeLogProbs(float[] normalizedSamples)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var inputTensor = new DenseTensor<float>(normalizedSamples, new[] { 1, normalizedSamples.Length });
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor(_inputName, inputTensor)
        };

        using var results = _session.Run(inputs);
        var output = results.First(r => r.Name == _outputName).AsTensor<float>();

        int[] dims = output.Dimensions.ToArray();
        if (dims.Length != 3)
        {
            throw new ScoringException(
                ScoringErrorCodes.ScoringFailed,
                $"Đầu ra ONNX không đúng dạng [1, T, V], nhận được shape [{string.Join(", ", dims)}].");
        }

        int timeSteps = dims[1];
        int vocabSize = dims[2];
        var logProbs = new float[timeSteps, vocabSize];

        for (int t = 0; t < timeSteps; t++)
        {
            float maxLogit = float.NegativeInfinity;
            for (int v = 0; v < vocabSize; v++)
            {
                float val = output[0, t, v];
                if (val > maxLogit) maxLogit = val;
            }

            double sumExp = 0.0;
            for (int v = 0; v < vocabSize; v++)
            {
                sumExp += Math.Exp(output[0, t, v] - maxLogit);
            }
            float logNorm = maxLogit + (float)Math.Log(sumExp);

            for (int v = 0; v < vocabSize; v++)
            {
                logProbs[t, v] = output[0, t, v] - logNorm;
            }
        }

        return logProbs;
    }

    private static Dictionary<string, int> LoadVocab(string vocabPath, out int blankId)
    {
        string json = File.ReadAllText(vocabPath);
        var raw = JsonSerializer.Deserialize<Dictionary<string, int>>(json)
            ?? throw new ScoringException(ScoringErrorCodes.ScoringFailed, "Không thể đọc nội dung vocab.json.");

        blankId = 0;
        if (raw.TryGetValue("<pad>", out int padId)) blankId = padId;
        else if (raw.TryGetValue("<blank>", out int blkId)) blankId = blkId;
        else if (raw.TryGetValue("[PAD]", out int brPadId)) blankId = brPadId;

        return raw;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _session.Dispose();
        _disposed = true;
    }
}
