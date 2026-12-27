namespace C09.Server.Scoring;

/// <summary>
/// Căn chỉnh bắt buộc (CTC Forced Alignment) và tính điểm Goodness of Pronunciation (GOP)
/// từ ma trận log-probabilities [T, V] của mô hình wav2vec2 phoneme.
/// </summary>
public sealed class GopAligner
{
    private readonly ScoringOptions _options;

    public GopAligner(ScoringOptions options)
    {
        _options = options;
    }

    /// <summary>
    /// Thực hiện alignment các âm vị mục tiêu trên chuỗi khung thời gian và tính điểm từng âm, từng từ, cả câu.
    /// </summary>
    /// <param name="logProbs">Ma trận [T, V] đã áp dụng log_softmax theo chiều V.</param>
    /// <param name="targetWords">Danh sách từ và âm vị ARPAbet mục tiêu.</param>
    /// <param name="tokenToId">Ánh xạ ký hiệu token (IPA/vocab của model) -> chỉ số cột trong logProbs.</param>
    public ScoringResult AlignAndScore(
        float[,] logProbs,
        IReadOnlyList<WordPhonemes> targetWords,
        IReadOnlyDictionary<string, int> tokenToId,
        int blankId = 0)
    {
        int timeSteps = logProbs.GetLength(0);
        if (timeSteps == 0 || targetWords.Count == 0)
        {
            return new ScoringResult { Overall = 0 };
        }

        // Trải phẳng danh sách âm vị mục tiêu kèm ứng viên token ID tương ứng
        var flatPhonemes = new List<(int WordIdx, int PhonemeIdx, string Arpa, int[] CandidateIds)>();
        for (int w = 0; w < targetWords.Count; w++)
        {
            var phones = targetWords[w].Phonemes;
            for (int p = 0; p < phones.Count; p++)
            {
                string arpa = PhonemeTips.StripStress(phones[p]);
                int[] ids = ResolveCandidateTokenIds(arpa, tokenToId);
                flatPhonemes.Add((w, p, arpa, ids));
            }
        }

        int n = flatPhonemes.Count;
        if (n == 0)
        {
            return new ScoringResult { Overall = 0 };
        }

        // 1. Tính xác suất mục tiêu p_target(t, i) = max_{id in candidates(i)} logP[t, id]
        // và xác suất cao nhất (max 경쟁) tại mỗi frame t để tính GOP.
        var maxLogProbPerFrame = new float[timeSteps];
        for (int t = 0; t < timeSteps; t++)
        {
            float maxLp = float.NegativeInfinity;
            int vocabSize = logProbs.GetLength(1);
            for (int v = 0; v < vocabSize; v++)
            {
                if (v == blankId) continue;
                float lp = logProbs[t, v];
                if (lp > maxLp) maxLp = lp;
            }
            maxLogProbPerFrame[t] = float.IsNegativeInfinity(maxLp) ? -10f : maxLp;
        }

        // 2. Viterbi Forced Alignment (monotonic) chia thời gian T khung cho N âm vị.
        // Đảm bảo mỗi âm vị chiếm ít nhất 1 khung thời gian (nếu T >= N).
        var dp = new double[n, timeSteps];
        var back = new int[n, timeSteps];
        for (int i = 0; i < n; i++)
        {
            for (int t = 0; t < timeSteps; t++)
            {
                dp[i, t] = double.NegativeInfinity;
                back[i, t] = -1;
            }
        }

        double ScoreFrame(int phonemeIdx, int t)
        {
            var ids = flatPhonemes[phonemeIdx].CandidateIds;
            if (ids.Length == 0) return -3.5; // Không có token trong vocab -> điểm trung bình thấp thay vì sập
            float best = float.NegativeInfinity;
            foreach (int id in ids)
            {
                float lp = logProbs[t, id];
                if (lp > best) best = lp;
            }
            return best;
        }

        dp[0, 0] = ScoreFrame(0, 0);
        for (int t = 1; t < timeSteps; t++)
        {
            dp[0, t] = dp[0, t - 1] + ScoreFrame(0, t);
            back[0, t] = 0;
        }

        for (int i = 1; i < n; i++)
        {
            int tStart = Math.Min(i, timeSteps - 1);
            for (int t = tStart; t < timeSteps; t++)
            {
                double emit = ScoreFrame(i, t);
                double stay = t > 0 ? dp[i, t - 1] : double.NegativeInfinity;
                double step = t > 0 ? dp[i - 1, t - 1] : double.NegativeInfinity;

                if (stay >= step)
                {
                    dp[i, t] = stay + emit;
                    back[i, t] = i;
                }
                else
                {
                    dp[i, t] = step + emit;
                    back[i, t] = i - 1;
                }
            }
        }

        // Backtrack để lấy đoạn frame [start, end] cho từng âm vị
        var alignment = new int[timeSteps];
        int cur = n - 1;
        for (int t = timeSteps - 1; t >= 0; t--)
        {
            alignment[t] = cur;
            int prev = back[cur, t];
            if (prev >= 0) cur = prev;
        }

        // 3. Tính GOP score cho từng âm vị: GOP(p) = mean_t( log P(p | t) - max_{q != blank} log P(q | t) )
        // Khi người học đọc chuẩn: GOP ≈ 0 -> điểm cao (gần 95-100).
        // Khi người học đọc lệch/sai: GOP âm sâu (ví dụ -5..-10) -> điểm thấp.
        var wordResults = targetWords.Select(w => new WordScore { Word = w.Word }).ToList();
        var allPhonemeScores = new List<int>(n);

        for (int i = 0; i < n; i++)
        {
            var meta = flatPhonemes[i];
            int count = 0;
            double gopSum = 0.0;
            double bestFrameProb = 0.0;

            for (int t = 0; t < timeSteps; t++)
            {
                if (alignment[t] != i) continue;
                double targetLp = ScoreFrame(i, t);
                double frameGop = Math.Min(0.0, targetLp - maxLogProbPerFrame[t]);
                gopSum += frameGop;
                count++;

                double p = Math.Exp(targetLp);
                if (p > bestFrameProb) bestFrameProb = p;
            }

            int score;
            if (count == 0)
            {
                score = 30;
            }
            else
            {
                double meanGop = gopSum / count;
                // Kết hợp giữa GOP trung bình và xác suất đỉnh của âm vị
                double gopScore = 100.0 * Math.Exp(meanGop / 4.2);
                double peakScore = 100.0 * Math.Pow(Math.Clamp(bestFrameProb, 0.0, 1.0), 0.35);
                score = (int)Math.Round(Math.Clamp(0.65 * gopScore + 0.35 * peakScore, 0.0, 100.0));
            }

            string status = _options.Classify(score);
            string tip = PhonemeTips.GetTip(meta.Arpa, status);

            wordResults[meta.WordIdx].Phonemes.Add(new PhonemeScore
            {
                Ph = meta.Arpa,
                Score = score,
                Status = status,
                Tip = tip
            });
            allPhonemeScores.Add(score);
        }

        // 4. Tính điểm từng từ và toàn câu
        foreach (var word in wordResults)
        {
            word.Score = word.Phonemes.Count > 0
                ? (int)Math.Round(word.Phonemes.Average(p => p.Score))
                : 0;
        }

        int overall = allPhonemeScores.Count > 0
            ? (int)Math.Round(allPhonemeScores.Average())
            : 0;

        return new ScoringResult
        {
            Overall = overall,
            Words = wordResults
        };
    }

    private static int[] ResolveCandidateTokenIds(string arpa, IReadOnlyDictionary<string, int> tokenToId)
    {
        var ids = new HashSet<int>();

        // Khớp trực tiếp ARPAbet nếu mô hình dùng vocab ARPAbet
        if (tokenToId.TryGetValue(arpa, out int directId))
        {
            ids.Add(directId);
        }
        if (tokenToId.TryGetValue(arpa.ToLowerInvariant(), out int lowerId))
        {
            ids.Add(lowerId);
        }

        // Khớp qua bảng ARPAbet -> IPA cho các mô hình espeak/wav2vec2 phổ biến
        if (PhonemeTips.ArpabetToIpa.TryGetValue(arpa, out string[]? ipas))
        {
            foreach (string ipa in ipas)
            {
                if (tokenToId.TryGetValue(ipa, out int ipaId))
                {
                    ids.Add(ipaId);
                }
            }
        }

        return ids.ToArray();
    }
}
