namespace C09.Server.Scoring;

/// <summary>
/// Ánh xạ âm vị ARPAbet <-> IPA và cung cấp gợi ý sửa phát âm (tip) bằng tiếng Việt.
/// Ưu tiên hướng dẫn chi tiết cho các âm người Việt thường mắc lỗi (TH, DH, SH, ZH, R, L, V, Z, S, F, phụ âm cuối...).
/// </summary>
public static class PhonemeTips
{
    /// <summary>
    /// Ánh xạ chuẩn từ ARPAbet (không dấu trọng âm) sang IPA của mô hình wav2vec2 phoneme (facebook/wav2vec2-lv-60-espeak-cv-ft hoặc tương đương).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> ArpabetToIpa =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            // Nguyên âm (Vowels)
            ["AA"] = new[] { "ɑ", "ɑː", "ɒ" },
            ["AE"] = new[] { "æ" },
            ["AH"] = new[] { "ʌ", "ə", "ɐ" },
            ["AO"] = new[] { "ɔ", "ɔː" },
            ["AW"] = new[] { "aʊ", "aw" },
            ["AY"] = new[] { "aɪ", "aj" },
            ["EH"] = new[] { "ɛ", "e" },
            ["ER"] = new[] { "ɝ", "ɚ", "ɜː", "ɜ" },
            ["EY"] = new[] { "eɪ", "ej" },
            ["IH"] = new[] { "ɪ", "i" },
            ["IY"] = new[] { "iː", "i" },
            ["OW"] = new[] { "oʊ", "əʊ", "o" },
            ["OY"] = new[] { "ɔɪ", "oj" },
            ["UH"] = new[] { "ʊ", "u" },
            ["UW"] = new[] { "uː", "u" },

            // Phụ âm (Consonants)
            ["B"] = new[] { "b" },
            ["CH"] = new[] { "tʃ", "t͡ʃ" },
            ["D"] = new[] { "d", "ɾ" },
            ["DH"] = new[] { "ð" },
            ["F"] = new[] { "f" },
            ["G"] = new[] { "ɡ", "g" },
            ["HH"] = new[] { "h" },
            ["JH"] = new[] { "dʒ", "d͡ʒ" },
            ["K"] = new[] { "k" },
            ["L"] = new[] { "l", "ɫ" },
            ["M"] = new[] { "m" },
            ["N"] = new[] { "n" },
            ["NG"] = new[] { "ŋ" },
            ["P"] = new[] { "p" },
            ["R"] = new[] { "ɹ", "r", "ɾ" },
            ["S"] = new[] { "s" },
            ["SH"] = new[] { "ʃ" },
            ["T"] = new[] { "t", "ɾ", "ʔ" },
            ["TH"] = new[] { "θ" },
            ["V"] = new[] { "v" },
            ["W"] = new[] { "w" },
            ["Y"] = new[] { "j" },
            ["Z"] = new[] { "z" },
            ["ZH"] = new[] { "ʒ" }
        };

    private static readonly IReadOnlyDictionary<string, string> Tips =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Nhóm âm người Việt hay sai nhất
            ["TH"] = "Đặt nhẹ đầu lưỡi giữa hai hàm răng trên và dưới, thổi hơi ra (không rung dây thanh). Tránh đọc thành 't' hoặc 's'.",
            ["DH"] = "Đặt đầu lưỡi giữa hai hàm răng giống âm /θ/ nhưng làm rung dây thanh quản (nghe như 'đ' nhẹ có hơi gió). Tránh đọc thành 'd' hoặc 'đ' tiếng Việt.",
            ["SH"] = "Tròn môi hơi chu ra trước, nâng thân lưỡi gần vòm miệng và thổi hơi mạnh không rung. Phân biệt với 's' (môi dẹt hơn).",
            ["ZH"] = "Đặt khẩu hình giống âm /ʃ/ (tròn môi nhẹ) nhưng làm rung dây thanh quản.",
            ["CH"] = "Chặn hơi bằng đầu lưỡi ở lợi trên rồi bật ra kèm tiếng xát nhẹ, chu môi. Không rung dây thanh.",
            ["JH"] = "Khẩu hình giống âm /tʃ/ nhưng bật âm kèm rung dây thanh quản (ví dụ: 'job', 'orange').",
            ["R"] = "Uốn nhẹ đầu lưỡi lên về phía sau nhưng KHÔNG chạm vòm miệng, môi hơi tròn. Tránh rung lưỡi hoặc đọc thành 'd/gi'.",
            ["L"] = "Chạm đầu lưỡi vào nướu sau răng cửa trên, để hơi thoát ra hai bên lưỡi. Chú ý giữ lưỡi chạm nướu cả khi 'l' ở cuối từ.",
            ["V"] = "Chạm nhẹ răng cửa trên vào môi dưới rồi thổi hơi kèm rung dây thanh. Tránh đọc thành 'd' hoặc 'b'.",
            ["F"] = "Chạm nhẹ răng cửa trên vào môi dưới và thổi hơi ra (không rung). Tránh đọc thành 'p' hoặc 'ph' kiểu Việt.",
            ["Z"] = "Đặt lưỡi giống âm /s/ nhưng làm rung dây thanh (tiếng vo ve như ong). Chú ý âm /z/ ở cuối từ.",
            ["S"] = "Khép nhẹ hai hàm răng, kéo nhẹ khóe môi và thổi hơi qua khe răng. Đừng nuốt âm /s/ khi đứng cuối từ.",
            ["P"] = "Khép chặt hai môi rồi bật mạnh một luồng hơi ra (không rung). Khi ở đầu từ có hơi bật rõ; cuối từ vẫn cần khép môi.",
            ["B"] = "Khép hai môi và bật ra kèm rung dây thanh. Khi ở cuối từ không thêm nguyên âm thừa.",
            ["T"] = "Chạm đầu lưỡi vào nướu trên rồi bật hơi dứt khoát (không rung). Đừng bỏ quên âm /t/ ở cuối từ.",
            ["D"] = "Chạm đầu lưỡi vào nướu trên và bật ra kèm rung dây thanh.",
            ["K"] = "Nâng cuống lưỡi chạm vòm mềm rồi bật hơi ra. Ở cuối từ nhớ kết thúc gọn âm 'k'.",
            ["G"] = "Nâng cuống lưỡi chạm vòm mềm và bật âm kèm rung dây thanh.",
            ["NG"] = "Nâng cuống lưỡi chạm vòm mềm để hơi đi qua mũi. Không tự ý thêm âm 'g' bật ra ở cuối nếu từ không yêu cầu.",
            ["HH"] = "Mở miệng theo nguyên âm kế tiếp và đẩy nhẹ luồng hơi từ cổ họng.",

            // Nguyên âm
            ["IY"] = "Nguyên âm /iː/ dài: kéo căng khóe môi sang hai bên (như mỉm cười) và giữ âm hơi dài hơn 'i' tiếng Việt.",
            ["IH"] = "Nguyên âm /ɪ/ ngắn: thả lỏng môi và lưỡi, phát âm ngắn gọn giữa 'i' và 'ê'. Phân biệt rõ với /iː/ ('ship' vs 'sheep').",
            ["UW"] = "Nguyên âm /uː/ dài: tròn môi rõ, hơi chu về trước và kéo dài âm.",
            ["UH"] = "Nguyên âm /ʊ/ ngắn: tròn môi nhẹ, thả lỏng và phát âm ngắn gọn (như 'book', 'good').",
            ["AE"] = "Nguyên âm /æ/: mở miệng rộng vừa theo chiều dọc và kéo ngang khóe môi, hạ thấp lưỡi (nằm giữa 'a' và 'e').",
            ["EH"] = "Nguyên âm /ɛ/: mở miệng tự nhiên, hạ lưỡi thấp hơn âm 'ê' tiếng Việt và phát âm ngắn gọn.",
            ["AA"] = "Nguyên âm /ɑː/: mở rộng miệng, hạ thấp cuống lưỡi và giữ âm dài, thoải mái.",
            ["AO"] = "Nguyên âm /ɔː/: tròn môi rõ, hạ hàm nhẹ và kéo hơi dài.",
            ["AH"] = "Nguyên âm /ʌ/ hoặc /ə/: thả lỏng hoàn toàn môi và lưỡi, phát âm ngắn và nhẹ ở giữa khoang miệng.",
            ["ER"] = "Nguyên âm /ɝ/: giữ môi hơi tròn và uốn nhẹ đầu lưỡi lên về phía sau (như 'bird', 'teacher').",
            ["EY"] = "Nguyên âm đôi /eɪ/: bắt đầu từ 'e' nhẹ rồi lướt mượt lên 'i' ngắn.",
            ["AY"] = "Nguyên âm đôi /aɪ/: bắt đầu mở miệng ở 'a' rồi lướt nhanh lên 'i'.",
            ["OY"] = "Nguyên âm đôi /ɔɪ/: bắt đầu tròn môi ở 'o' rồi lướt lên 'i'.",
            ["AW"] = "Nguyên âm đôi /aʊ/: bắt đầu mở miệng ở 'a' rồi khép tròn môi dần về 'u'.",
            ["OW"] = "Nguyên âm đôi /oʊ/: bắt đầu ở 'o' thư giãn rồi khép tròn môi nhỏ dần về 'u'.",

            // Các phụ âm còn lại
            ["M"] = "Khép hai môi tự nhiên và đẩy hơi rung qua mũi.",
            ["N"] = "Chạm đầu lưỡi vào nướu trên và đẩy hơi rung qua mũi.",
            ["W"] = "Chu tròn môi chặt như sắp nói 'u' rồi mở nhanh sang nguyên âm sau.",
            ["Y"] = "Nâng phần giữa lưỡi gần vòm cứng (như bắt đầu 'i') rồi lướt nhanh sang nguyên âm sau."
        };

    /// <summary>
    /// Lấy gợi ý sửa phát âm theo trạng thái điểm: "good" trả về chuỗi rỗng theo giao kèo.
    /// </summary>
    public static string GetTip(string phoneme, string status)
    {
        if (string.Equals(status, PhonemeStatus.Good, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string clean = StripStress(phoneme);
        if (Tips.TryGetValue(clean, out string? tip))
        {
            return tip;
        }

        return $"Hãy nghe lại câu mẫu và chú ý phát âm rõ âm /{clean}/.";
    }

    /// <summary>
    /// Loại bỏ dấu trọng âm (0, 1, 2) của ARPAbet, ví dụ "AE1" -> "AE".
    /// </summary>
    public static string StripStress(string phoneme)
    {
        if (string.IsNullOrWhiteSpace(phoneme)) return string.Empty;
        return phoneme.Trim().TrimEnd('0', '1', '2').ToUpperInvariant();
    }
}
