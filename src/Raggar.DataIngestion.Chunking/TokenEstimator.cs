namespace Raggar.DataIngestion.Chunking;

/// <summary>
/// A rough token count, for sizing chunks before any tokenizer is wired in.
/// </summary>
/// <remarks>
/// Chunk boundaries only need to be approximately right, and a real tokenizer (or an HTTP call to
/// one) would make chunking depend on a model. CJK is counted as one token per character and
/// everything else as one per four characters, which tracks how both kinds of text are actually
/// split by the models this project targets. Replace it through
/// <see cref="DocumentChunkerOptions.CountTokens"/> when a real tokenizer is available.
/// </remarks>
public static class TokenEstimator
{
    /// <summary>Estimated token count of <paramref name="text"/>.</summary>
    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int wide = 0;
        foreach (char c in text)
        {
            if (IsWide(c))
            {
                wide++;
            }
        }

        int narrow = text.Length - wide;
        return wide + ((narrow + 3) / 4);
    }

    private static bool IsWide(char c) =>
        c is >= '\u3040' and <= '\u30ff'      // kana
          or >= '\u3400' and <= '\u4dbf'      // CJK extension A
          or >= '\u4e00' and <= '\u9fff'      // CJK unified
          or >= '\uf900' and <= '\ufaff'      // compatibility ideographs
          or >= '\uff00' and <= '\uffef';     // full-width forms
}