namespace Lembos.Core;

/// <summary>
/// Puts "a" or "an" in front of a word that a message gets at run time — a type name, a closed-set value, a length of
/// time — so <c>AwsAccount</c> reads "an AwsAccount" and <c>HttpsToken</c> reads "a HttpsToken".
/// </summary>
/// <remarks>
/// The rule follows the sound of the first word, not its first letter: "an hour", "a user", "an 8-hour grace".
/// </remarks>
public static class Article
{
    /// <summary>Word starts that have a vowel letter but a consonant sound.</summary>
    private static readonly string[] ConsonantSound =
        ["eu", "one", "once", "uni", "use", "usu", "uti", "ul", "ur", "uu"];

    /// <summary>Words that start with a consonant letter but a vowel sound.</summary>
    private static readonly string[] VowelSound = ["hour", "honest", "honor", "honour", "heir"];

    /// <summary>Letters whose own name starts with a vowel sound: "an SSH", "an HTTP", "a URL".</summary>
    private const string LettersSaidWithAVowel = "AEFHILMNORSX";

    /// <summary>The word with its article: <c>an environment</c>, <c>a component</c>.</summary>
    public static string Before(object? word) => $"{Of(word)} {word}";

    /// <summary>As <see cref="Before"/>, for the start of a sentence: <c>An environment</c>.</summary>
    public static string CapitalBefore(object? word)
    {
        var phrase = Before(word);
        return char.ToUpperInvariant(phrase[0]) + phrase[1..];
    }

    public static string Of(object? word)
    {
        var text = word?.ToString()?.TrimStart() ?? string.Empty;

        if (text.Length == 0)
            return "a";

        if (char.IsDigit(text[0]))
            return DigitsAreSaidWithAVowel(text) ? "an" : "a";

        var first = char.ToUpperInvariant(text[0]);
        var isAcronym = text.Length > 1 && text.TakeWhile(char.IsLetter).All(char.IsUpper);

        if (isAcronym)
            return LettersSaidWithAVowel.Contains(first) ? "an" : "a";

        var lower = text.ToLowerInvariant();

        if (VowelSound.Any(lower.StartsWith))
            return "an";

        if (ConsonantSound.Any(lower.StartsWith))
            return "a";

        return "AEIOU".Contains(first) ? "an" : "a";
    }

    /// <summary>"eight", "eleven" and "eighteen" start with a vowel sound; so do 80 to 89 and 800 to 899.</summary>
    private static bool DigitsAreSaidWithAVowel(string text)
    {
        var number = new string(text.TakeWhile(char.IsDigit).ToArray());

        return number is "11" or "18" || (number[0] == '8' && number.Length <= 3);
    }
}
