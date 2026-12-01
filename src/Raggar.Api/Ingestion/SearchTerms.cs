using System.Text;

namespace Raggar.Api.Ingestion;

/// <summary>
/// Turns text into the terms the database indexes, without a dictionary.
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL's text search does not segment Chinese: <c>to_tsvector</c> treats a whole sentence as
/// one token. The two ways out are a parser extension (<c>zhparser</c>, needs to be installed on
/// the server) or doing the segmentation here. This is the second option — overlapping character
/// bigrams for CJK and lower-cased words for everything else — so a stock Postgres is enough and
/// the behaviour is identical on every machine.
/// </para>
/// <para>
/// Bigrams are emitted once per occurrence, not deduplicated: the generated <c>tsv</c> keeps term
/// positions, and term frequency is exactly what makes ranking work.
/// </para>
/// </remarks>
public static class SearchTerms
{
    /// <summary>Space-separated terms for <paramref name="text"/>, ready for <c>to_tsvector('simple', ...)</c>.</summary>
    public static string Build(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var word = new StringBuilder(32);
        char previous = '\0';
        bool previousWasCjk = false;

        foreach (char c in text)
        {
            if (IsCjk(c))
            {
                FlushWord(builder, word);
                if (previousWasCjk)
                {
                    builder.Append(previous).Append(c).Append(' ');
                }

                previous = c;
                previousWasCjk = true;
                continue;
            }

            previousWasCjk = false;

            if (char.IsLetterOrDigit(c))
            {
                word.Append(char.ToLowerInvariant(c));
            }
            else
            {
                FlushWord(builder, word);
            }
        }

        FlushWord(builder, word);
        return builder.ToString().TrimEnd();
    }

    private static void FlushWord(StringBuilder builder, StringBuilder word)
    {
        if (word.Length == 0)
        {
            return;
        }

        // Single Latin letters carry no meaning as search terms and would match everything.
        if (word.Length > 1)
        {
            builder.Append(word).Append(' ');
        }

        word.Clear();
    }

    private static bool IsCjk(char c) =>
        c is >= '\u3040' and <= '\u30ff'
          or >= '\u3400' and <= '\u4dbf'
          or >= '\u4e00' and <= '\u9fff'
          or >= '\uf900' and <= '\ufaff';
}