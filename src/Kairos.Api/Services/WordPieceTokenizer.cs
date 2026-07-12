using System.Text;

namespace Kairos.Api.Services;

/// <summary>
/// Minimal BERT-style WordPiece tokenizer (basic tokenization + greedy longest-match wordpiece),
/// matching the preprocessing used by sentence-transformers/all-MiniLM-L6-v2 (bert-base-uncased vocab).
/// Self-contained so embedding generation has no dependency on an external tokenizer library.
/// </summary>
public sealed class WordPieceTokenizer
{
    private const string UnkToken = "[UNK]";
    private const string ClsToken = "[CLS]";
    private const string SepToken = "[SEP]";
    private const string PadToken = "[PAD]";
    private const int MaxInputCharsPerWord = 100;

    private readonly Dictionary<string, int> _vocab;

    public int PadId { get; }
    public int ClsId { get; }
    public int SepId { get; }
    public int UnkId { get; }

    public WordPieceTokenizer(string vocabPath)
    {
        _vocab = new Dictionary<string, int>();
        var lines = File.ReadAllLines(vocabPath);
        for (var i = 0; i < lines.Length; i++)
            _vocab[lines[i]] = i;

        PadId = _vocab.GetValueOrDefault(PadToken, 0);
        ClsId = _vocab.GetValueOrDefault(ClsToken, 101);
        SepId = _vocab.GetValueOrDefault(SepToken, 102);
        UnkId = _vocab.GetValueOrDefault(UnkToken, 100);
    }

    public (int[] InputIds, int[] AttentionMask, int[] TokenTypeIds) Encode(string text, int maxLength)
    {
        var wordPieces = new List<int> { ClsId };
        foreach (var word in BasicTokenize(text))
        {
            wordPieces.AddRange(WordPieceTokenize(word));
            if (wordPieces.Count >= maxLength - 1) break;
        }

        if (wordPieces.Count > maxLength - 1)
            wordPieces = wordPieces.Take(maxLength - 1).ToList();
        wordPieces.Add(SepId);

        var attentionMask = Enumerable.Repeat(1, wordPieces.Count).ToArray();
        var tokenTypeIds = new int[wordPieces.Count];

        return (wordPieces.ToArray(), attentionMask, tokenTypeIds);
    }

    private static IEnumerable<string> BasicTokenize(string text)
    {
        text = text.ToLowerInvariant();
        var sb = new StringBuilder();
        var tokens = new List<string>();

        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                FlushToken(sb, tokens);
            }
            else if (IsPunctuation(ch) || IsCjk(ch))
            {
                FlushToken(sb, tokens);
                tokens.Add(ch.ToString());
            }
            else if (char.IsControl(ch))
            {
                // skip control chars
            }
            else
            {
                sb.Append(ch);
            }
        }
        FlushToken(sb, tokens);
        return tokens;
    }

    private static void FlushToken(StringBuilder sb, List<string> tokens)
    {
        if (sb.Length > 0)
        {
            tokens.Add(sb.ToString());
            sb.Clear();
        }
    }

    private static bool IsPunctuation(char ch)
    {
        var cp = (int)ch;
        if ((cp >= 33 && cp <= 47) || (cp >= 58 && cp <= 64) || (cp >= 91 && cp <= 96) || (cp >= 123 && cp <= 126))
            return true;
        var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
        return cat is System.Globalization.UnicodeCategory.ConnectorPunctuation
            or System.Globalization.UnicodeCategory.DashPunctuation
            or System.Globalization.UnicodeCategory.OpenPunctuation
            or System.Globalization.UnicodeCategory.ClosePunctuation
            or System.Globalization.UnicodeCategory.InitialQuotePunctuation
            or System.Globalization.UnicodeCategory.FinalQuotePunctuation
            or System.Globalization.UnicodeCategory.OtherPunctuation
            or System.Globalization.UnicodeCategory.MathSymbol
            or System.Globalization.UnicodeCategory.CurrencySymbol
            or System.Globalization.UnicodeCategory.ModifierSymbol
            or System.Globalization.UnicodeCategory.OtherSymbol;
    }

    private static bool IsCjk(char ch)
    {
        var cp = (int)ch;
        return (cp >= 0x4E00 && cp <= 0x9FFF) || (cp >= 0x3400 && cp <= 0x4DBF) || (cp >= 0xF900 && cp <= 0xFAFF);
    }

    private List<int> WordPieceTokenize(string word)
    {
        if (word.Length > MaxInputCharsPerWord)
            return new List<int> { UnkId };

        var outputTokens = new List<int>();
        var start = 0;
        var isBad = false;

        while (start < word.Length)
        {
            var end = word.Length;
            string? curSubstr = null;
            int curId = -1;

            while (start < end)
            {
                var substr = word[start..end];
                if (start > 0) substr = "##" + substr;
                if (_vocab.TryGetValue(substr, out var id))
                {
                    curSubstr = substr;
                    curId = id;
                    break;
                }
                end--;
            }

            if (curSubstr == null)
            {
                isBad = true;
                break;
            }

            outputTokens.Add(curId);
            start = end;
        }

        return isBad ? new List<int> { UnkId } : outputTokens;
    }
}
