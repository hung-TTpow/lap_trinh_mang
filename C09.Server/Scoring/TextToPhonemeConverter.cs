using System.Diagnostics;
using System.Text.RegularExpressions;

namespace C09.Server.Scoring;

/// <summary>
/// Kết quả tách từ và chuyển sang âm vị ARPAbet.
/// </summary>
public sealed record WordPhonemes(string Word, IReadOnlyList<string> Phonemes);

/// <summary>
/// Chuyển đổi câu tiếng Anh sang danh sách từ và âm vị ARPAbet (không dấu trọng âm).
/// Ưu tiên theo thứ tự:
/// 1. File từ điển CMUdict (data/cmudict.txt) nếu tồn tại.
/// 2. Bộ từ điển tích hợp sẵn cho các từ tiếng Anh phổ biến.
/// 3. espeak-ng (nếu bật EnableEspeakFallback và máy có cài).
/// 4. Bộ quy tắc G2P dự phòng đơn giản để không bao giờ bị lỗi với từ lạ.
/// </summary>
public sealed class TextToPhonemeConverter
{
    private static readonly Regex WordRegex = new(@"[A-Za-z']+", RegexOptions.Compiled);
    private readonly Dictionary<string, string[]> _dict = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _enableEspeakFallback;

    public int DictionarySize => _dict.Count;

    public TextToPhonemeConverter(string? cmuDictPath = null, bool enableEspeakFallback = false)
    {
        _enableEspeakFallback = enableEspeakFallback;
        LoadBuiltInMiniDict();

        if (!string.IsNullOrWhiteSpace(cmuDictPath) && File.Exists(cmuDictPath))
        {
            LoadCmuDictFile(cmuDictPath);
        }
    }

    public IReadOnlyList<WordPhonemes> Convert(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<WordPhonemes>();
        }

        var result = new List<WordPhonemes>();
        foreach (Match match in WordRegex.Matches(text))
        {
            string rawWord = match.Value.Trim('\'');
            if (string.IsNullOrEmpty(rawWord)) continue;

            string[] phonemes = LookupWord(rawWord);
            result.Add(new WordPhonemes(rawWord.ToLowerInvariant(), phonemes));
        }
        return result;
    }

    public string[] LookupWord(string word)
    {
        string normalized = word.Trim().ToUpperInvariant();
        if (_dict.TryGetValue(normalized, out string[]? phones))
        {
            return phones;
        }

        if (_enableEspeakFallback)
        {
            var espeakPhones = TryConvertWithEspeak(word);
            if (espeakPhones.Length > 0)
            {
                return espeakPhones;
            }
        }

        return FallbackRuleBasedG2P(normalized);
    }

    private void LoadCmuDictFile(string path)
    {
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(";;;")) continue;

            // Format chuẩn CMUdict: "CAT  K AE1 T" hoặc "CAT(2)  K AE1 T"
            int commentIdx = line.IndexOf('#');
            string content = commentIdx >= 0 ? line[..commentIdx] : line;
            var parts = content.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string word = parts[0];
            // Bỏ qua các biến thể phát âm thứ 2, 3 như "READ(2)"
            if (word.Contains('(')) continue;

            var phones = new string[parts.Length - 1];
            for (int i = 1; i < parts.Length; i++)
            {
                phones[i - 1] = PhonemeTips.StripStress(parts[i]);
            }

            _dict[word] = phones;
        }
    }

    private static string[] TryConvertWithEspeak(string word)
    {
        try
        {
            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo
            {
                FileName = "espeak-ng",
                Arguments = $"-q --ipa -v en-us \"{word.Replace("\"", "")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            if (!proc.Start()) return Array.Empty<string>();
            string ipa = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(1000);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(ipa)) return Array.Empty<string>();

            return MapIpaStringToArpabet(ipa);
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string[] MapIpaStringToArpabet(string ipa)
    {
        string cleaned = ipa.Replace("ˈ", "").Replace("ˌ", "").Replace("ː", "").Trim();
        var result = new List<string>();
        int i = 0;

        while (i < cleaned.Length)
        {
            if (i + 1 < cleaned.Length)
            {
                string two = cleaned.Substring(i, 2);
                string? mapped2 = two switch
                {
                    "tʃ" => "CH",
                    "dʒ" => "JH",
                    "aɪ" => "AY",
                    "aʊ" => "AW",
                    "eɪ" => "EY",
                    "oʊ" => "OW",
                    "ɔɪ" => "OY",
                    _ => null
                };
                if (mapped2 != null)
                {
                    result.Add(mapped2);
                    i += 2;
                    continue;
                }
            }

            char c = cleaned[i];
            string? mapped1 = c switch
            {
                'ɑ' or 'ɒ' => "AA",
                'æ' => "AE",
                'ʌ' or 'ə' or 'ɐ' => "AH",
                'ɔ' => "AO",
                'ɛ' or 'e' => "EH",
                'ɝ' or 'ɚ' or 'ɜ' => "ER",
                'ɪ' => "IH",
                'i' => "IY",
                'ʊ' => "UH",
                'u' => "UW",
                'b' => "B",
                'd' or 'ɾ' => "D",
                'ð' => "DH",
                'f' => "F",
                'g' or 'ɡ' => "G",
                'h' => "HH",
                'k' => "K",
                'l' or 'ɫ' => "L",
                'm' => "M",
                'n' => "N",
                'ŋ' => "NG",
                'p' => "P",
                'r' or 'ɹ' => "R",
                's' => "S",
                'ʃ' => "SH",
                't' => "T",
                'θ' => "TH",
                'v' => "V",
                'w' => "W",
                'j' => "Y",
                'z' => "Z",
                'ʒ' => "ZH",
                _ => null
            };
            if (mapped1 != null) result.Add(mapped1);
            i++;
        }

        return result.ToArray();
    }

    private static string[] FallbackRuleBasedG2P(string word)
    {
        var phones = new List<string>();
        int i = 0;

        while (i < word.Length)
        {
            if (i + 1 < word.Length)
            {
                string two = word.Substring(i, 2);
                string? digraph = two switch
                {
                    "TH" => "TH",
                    "SH" => "SH",
                    "CH" => "CH",
                    "PH" => "F",
                    "NG" => "NG",
                    "CK" => "K",
                    "EE" => "IY",
                    "OO" => "UW",
                    "AI" => "EY",
                    "AY" => "EY",
                    "OU" => "AW",
                    "OW" => "OW",
                    "OI" => "OY",
                    "OY" => "OY",
                    "ER" => "ER",
                    "IR" => "ER",
                    "UR" => "ER",
                    "AR" => "AA",
                    "OR" => "AO",
                    _ => null
                };

                if (digraph != null)
                {
                    if (digraph is "AA" or "AO")
                    {
                        phones.Add(digraph);
                        phones.Add("R");
                    }
                    else
                    {
                        phones.Add(digraph);
                    }
                    i += 2;
                    continue;
                }
            }

            char c = word[i];
            if (c == 'E' && i == word.Length - 1 && word.Length > 2)
            {
                i++;
                continue; // 'e' câm cuối từ
            }

            string? mapped = c switch
            {
                'A' => "AE",
                'B' => "B",
                'C' => "K",
                'D' => "D",
                'E' => "EH",
                'F' => "F",
                'G' => "G",
                'H' => "HH",
                'I' => "IH",
                'J' => "JH",
                'K' => "K",
                'L' => "L",
                'M' => "M",
                'N' => "N",
                'O' => "AA",
                'P' => "P",
                'Q' => "K",
                'R' => "R",
                'S' => "S",
                'T' => "T",
                'U' => "AH",
                'V' => "V",
                'W' => "W",
                'X' => "K",
                'Y' => "Y",
                'Z' => "Z",
                _ => null
            };

            if (mapped != null) phones.Add(mapped);
            if (c == 'X') phones.Add("S");
            i++;
        }

        return phones.Count > 0 ? phones.ToArray() : new[] { "AH" };
    }

    private void LoadBuiltInMiniDict()
    {
        // Tập từ vựng lõi đủ dùng cho kiểm thử nhanh khi chưa có file data/cmudict.txt
        var entries = new (string Word, string Phones)[]
        {
            ("A", "AH"), ("AN", "AE N"), ("THE", "DH AH"), ("AND", "AE N D"),
            ("I", "AY"), ("YOU", "Y UW"), ("WE", "W IY"), ("THEY", "DH EY"),
            ("HE", "HH IY"), ("SHE", "SH IY"), ("IT", "IH T"), ("THIS", "DH IH S"),
            ("THAT", "DH AE T"), ("IS", "IH Z"), ("ARE", "AA R"), ("WAS", "W AA Z"),
            ("TO", "T UW"), ("IN", "IH N"), ("ON", "AA N"), ("AT", "AE T"),
            ("FOR", "F AO R"), ("OF", "AH V"), ("WITH", "W IH DH"), ("MY", "M AY"),
            ("HELLO", "HH AH L OW"), ("WORLD", "W ER L D"), ("GOOD", "G UH D"),
            ("MORNING", "M AO R N IH NG"), ("EVENING", "IY V N IH NG"),
            ("THANK", "TH AE NG K"), ("THANKS", "TH AE NG K S"),
            ("THINK", "TH IH NG K"), ("THREE", "TH R IY"), ("THESE", "DH IY Z"),
            ("THOSE", "DH OW Z"), ("BROTHER", "B R AH DH ER"), ("MOTHER", "M AH DH ER"),
            ("FATHER", "F AA DH ER"), ("WEATHER", "W EH DH ER"),
            ("CAT", "K AE T"), ("DOG", "D AO G"), ("BIRD", "B ER D"), ("FISH", "F IH SH"),
            ("BOOK", "B UH K"), ("SCHOOL", "S K UW L"), ("TEACHER", "T IY CH ER"),
            ("STUDENT", "S T UW D AH N T"), ("ENGLISH", "IH NG G L IH SH"),
            ("PRACTICE", "P R AE K T IH S"), ("PRONUNCIATION", "P R AH N AH N S IY EY SH AH N"),
            ("SPEAK", "S P IY K"), ("READ", "R IY D"), ("WRITE", "R AY T"),
            ("LISTEN", "L IH S AH N"), ("LOVE", "L AH V"), ("LIKE", "L AY K"),
            ("VERY", "V EH R IY"), ("NICE", "N AY S"), ("MEET", "M IY T"),
            ("TODAY", "T AH D EY"), ("TOMORROW", "T AH M AA R OW"),
            ("HAPPY", "HH AE P IY"), ("TIME", "T AY M"), ("WORK", "W ER K"),
            ("NAME", "N EY M"), ("HOME", "HH OW M"), ("WATER", "W AO T ER"),
            ("SHEEP", "SH IY P"), ("SHIP", "SH IH P"), ("SHOES", "SH UW Z"),
            ("CHAIR", "CH EH R"), ("JOB", "JH AA B"), ("ORANGE", "AO R IH N JH"),
            ("ZOO", "Z UW"), ("ZERO", "Z IH R OW"), ("VOICE", "V OY S"),
            ("LIGHT", "L AY T"), ("RIGHT", "R AY T"), ("RED", "R EH D"),
            ("PLAY", "P L EY"), ("PLEASE", "P L IY Z"), ("FRIEND", "F R EH N D"),
            ("HOW", "HH AW"), ("WHAT", "W AA T"), ("WHERE", "W EH R"), ("WHEN", "W EH N"),
            ("WHO", "HH UW"), ("WHY", "W AY"), ("HAVE", "HH AE V"), ("CAN", "K AE N")
        };

        foreach (var (word, phones) in entries)
        {
            _dict[word] = phones.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
