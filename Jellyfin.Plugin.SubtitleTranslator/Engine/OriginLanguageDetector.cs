using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.SubtitleTranslator.Engine;

/// <summary>Detected original language of a title and which metadata signal identified it.</summary>
public sealed record OriginResult(string Language, string Source);

/// <summary>Minimal projection of an audio stream used for origin-language detection.</summary>
public sealed record AudioTrackInfo(string? Language, bool IsDefault);

/// <summary>Minimal projection of a text subtitle stream used for source-subtitle ranking.</summary>
public sealed record SubtitleCandidate(string Language, bool IsForced, bool IsHearingImpaired, string? Title);

/// <summary>
/// Determines a title's original language (country -> original title script -> audio track)
/// and ranks available text subtitle tracks so translations start from the original language
/// rather than an arbitrary intermediate translation.
/// </summary>
public static partial class OriginLanguageDetector
{
    public static readonly Dictionary<string, string[]> LanguageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Korean"] = ["kor", "ko"],
        ["Japanese"] = ["jpn", "ja"],
        ["Chinese"] = ["chi", "zho", "zh", "cmn", "yue", "zh-hans", "zh-hant", "zh-cn", "zh-tw", "zh-hk"],
        ["English"] = ["eng", "en"],
        ["German"] = ["ger", "deu", "de"],
        ["French"] = ["fre", "fra", "fr"],
        ["Spanish"] = ["spa", "es"],
        ["Italian"] = ["ita", "it"],
        ["Thai"] = ["tha", "th"],
        ["Turkish"] = ["tur", "tr"],
        ["Russian"] = ["rus", "ru"],
        ["Portuguese"] = ["por", "pt"],
        ["Vietnamese"] = ["vie", "vi"],
        ["Indonesian"] = ["ind", "id"],
        ["Hindi"] = ["hin", "hi"],
        ["Arabic"] = ["ara", "ar"],
        ["Polish"] = ["pol", "pl"],
        ["Dutch"] = ["dut", "nld", "nl"],
        ["Swedish"] = ["swe", "sv"],
        ["Danish"] = ["dan", "da"],
        ["Norwegian"] = ["nor", "nob", "no", "nb"],
        ["Finnish"] = ["fin", "fi"],
    };

    private static readonly Dictionary<string, string> CountryToLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["South Korea"] = "Korean",
        ["Korea"] = "Korean",
        ["Republic of Korea"] = "Korean",
        ["North Korea"] = "Korean",
        ["KR"] = "Korean",
        ["KOR"] = "Korean",

        ["China"] = "Chinese",
        ["People's Republic of China"] = "Chinese",
        ["Mainland China"] = "Chinese",
        ["Taiwan"] = "Chinese",
        ["Hong Kong"] = "Chinese",
        ["Macau"] = "Chinese",
        ["Macao"] = "Chinese",
        ["CN"] = "Chinese",
        ["CHN"] = "Chinese",
        ["TW"] = "Chinese",
        ["TWN"] = "Chinese",
        ["HK"] = "Chinese",
        ["HKG"] = "Chinese",

        ["Japan"] = "Japanese",
        ["JP"] = "Japanese",
        ["JPN"] = "Japanese",

        ["Thailand"] = "Thai",
        ["TH"] = "Thai",

        ["Turkey"] = "Turkish",
        ["Türkiye"] = "Turkish",
        ["TR"] = "Turkish",

        ["France"] = "French",
        ["FR"] = "French",

        ["Spain"] = "Spanish",
        ["Mexico"] = "Spanish",
        ["Argentina"] = "Spanish",
        ["Colombia"] = "Spanish",
        ["Chile"] = "Spanish",
        ["Peru"] = "Spanish",
        ["ES"] = "Spanish",
        ["MX"] = "Spanish",

        ["Italy"] = "Italian",
        ["IT"] = "Italian",

        ["Brazil"] = "Portuguese",
        ["Portugal"] = "Portuguese",
        ["BR"] = "Portuguese",
        ["PT"] = "Portuguese",

        ["Russia"] = "Russian",
        ["Soviet Union"] = "Russian",
        ["RU"] = "Russian",

        ["India"] = "Hindi",
        ["IN"] = "Hindi",

        ["Germany"] = "German",
        ["Austria"] = "German",
        ["DE"] = "German",
        ["AT"] = "German",

        ["United States"] = "English",
        ["United States of America"] = "English",
        ["United Kingdom"] = "English",
        ["Great Britain"] = "English",
        ["Canada"] = "English",
        ["Australia"] = "English",
        ["New Zealand"] = "English",
        ["Ireland"] = "English",
        ["US"] = "English",
        ["USA"] = "English",
        ["UK"] = "English",
        ["GB"] = "English",

        ["Vietnam"] = "Vietnamese",
        ["VN"] = "Vietnamese",

        ["Indonesia"] = "Indonesian",
        ["ID"] = "Indonesian",

        ["Poland"] = "Polish",
        ["PL"] = "Polish",

        ["Netherlands"] = "Dutch",
        ["NL"] = "Dutch",

        ["Sweden"] = "Swedish",
        ["SE"] = "Swedish",

        ["Denmark"] = "Danish",
        ["DK"] = "Danish",

        ["Norway"] = "Norwegian",
        ["NO"] = "Norwegian",

        ["Finland"] = "Finnish",
        ["FI"] = "Finnish",

        ["Egypt"] = "Arabic",
        ["Saudi Arabia"] = "Arabic",
        ["United Arab Emirates"] = "Arabic",
        ["Lebanon"] = "Arabic",
        ["Jordan"] = "Arabic",
        ["Morocco"] = "Arabic",
    };

    /// <summary>Normalizes an ISO code or language name to its canonical English name.</summary>
    public static string LanguageName(string code)
    {
        code = code.Trim();
        foreach (var (name, codes) in LanguageCodes)
        {
            if (codes.Contains(code, StringComparer.OrdinalIgnoreCase) || name.Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        // Handle BCP-47 subtags such as "zh-Hans" or "pt-BR" by falling back to the primary subtag.
        int dash = code.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0)
        {
            var primary = code[..dash];
            foreach (var (name, codes) in LanguageCodes)
            {
                if (codes.Contains(primary, StringComparer.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }

        return code;
    }

    public static string? LanguageFromCountry(string? country)
    {
        if (string.IsNullOrWhiteSpace(country))
        {
            return null;
        }

        return CountryToLanguage.TryGetValue(country.Trim(), out var lang) ? lang : null;
    }

    /// <summary>Detects a non-Latin script in an original title. Disambiguates pure Kanji using audio tracks when available.</summary>
    public static string? LanguageFromScript(string? title, IReadOnlyList<AudioTrackInfo>? audioTracks = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        if (Hangul().IsMatch(title))
        {
            return "Korean";
        }

        if (Kana().IsMatch(title))
        {
            return "Japanese";
        }

        if (ThaiScript().IsMatch(title))
        {
            return "Thai";
        }

        if (ArabicScript().IsMatch(title))
        {
            return "Arabic";
        }

        if (Devanagari().IsMatch(title))
        {
            return "Hindi";
        }

        if (Cyrillic().IsMatch(title))
        {
            return "Russian";
        }

        if (Hanzi().IsMatch(title))
        {
            var audioLangs = NormalizedAudioLanguages(audioTracks);
            if (audioLangs.Contains("Japanese", StringComparer.OrdinalIgnoreCase)
                && !audioLangs.Contains("Chinese", StringComparer.OrdinalIgnoreCase))
            {
                return "Japanese";
            }

            return "Chinese";
        }

        return null;
    }

    /// <summary>
    /// Detects the title's original language using a 3-step cascade:
    /// 1. ProductionLocations (country metadata, with title/audio tie-breaking for co-productions),
    /// 2. OriginalTitle script (reliable for Asian dramas where TV scrapers leave country empty),
    /// 3. Audio tracks (default track, else first tagged track).
    /// </summary>
    public static OriginResult? Detect(
        IReadOnlyList<string>? productionLocations,
        string? originalTitle,
        IReadOnlyList<AudioTrackInfo>? audioTracks)
    {
        var titleLang = LanguageFromScript(originalTitle, audioTracks);
        var audioLangs = NormalizedAudioLanguages(audioTracks);

        // 1. Country of origin
        var countryLangs = (productionLocations ?? [])
            .Select(LanguageFromCountry)
            .Where(l => !string.IsNullOrEmpty(l))
            .Select(l => l!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (countryLangs.Count == 1)
        {
            return new OriginResult(countryLangs[0], "country");
        }

        if (countryLangs.Count > 1)
        {
            if (titleLang is not null && countryLangs.Contains(titleLang, StringComparer.OrdinalIgnoreCase))
            {
                return new OriginResult(titleLang, "country+title");
            }

            var audioMatch = countryLangs.FirstOrDefault(c => audioLangs.Contains(c, StringComparer.OrdinalIgnoreCase));
            if (audioMatch is not null)
            {
                return new OriginResult(audioMatch, "country+audio");
            }

            return new OriginResult(countryLangs[0], "country");
        }

        // 2. Original title script (beats raw audio because dubbed releases can have English audio)
        if (titleLang is not null)
        {
            return new OriginResult(titleLang, "title");
        }

        // 3. Audio track language
        if (audioTracks is { Count: > 0 })
        {
            var validTracks = audioTracks
                .Select(t => (Lang: NormalizeAudio(t.Language), t.IsDefault))
                .Where(t => t.Lang is not null)
                .ToList();

            if (validTracks.Count > 0)
            {
                var defaultTrack = validTracks.FirstOrDefault(t => t.IsDefault);
                if (defaultTrack.Lang is not null)
                {
                    return new OriginResult(defaultTrack.Lang, "audio");
                }

                return new OriginResult(validTracks[0].Lang!, "audio");
            }
        }

        return null;
    }

    /// <summary>
    /// Computes the preference rank for a subtitle language (lower is better):
    /// - 0: matches the detected original language of the title,
    /// - 1: English as preferred bridge language when the original language subtitle is missing (and target is not English),
    /// - 2+: position in the user's configured source languages list.
    /// </summary>
    public static int LanguageRank(string streamLanguage, IReadOnlyList<string> sources, string? originLanguage, string targetLanguage)
    {
        if (!string.IsNullOrEmpty(originLanguage))
        {
            if (streamLanguage.Equals(originLanguage, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (!targetLanguage.Equals("English", StringComparison.OrdinalIgnoreCase)
                && streamLanguage.Equals("English", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
        }

        for (int i = 0; i < sources.Count; i++)
        {
            if (sources[i].Equals(streamLanguage, StringComparison.OrdinalIgnoreCase))
            {
                return 2 + i;
            }
        }

        return 2 + sources.Count;
    }

    /// <summary>
    /// Picks the index of the best subtitle candidate among already-filtered text streams,
    /// or -1 if none matches <paramref name="sources"/>.
    /// Priority: non-forced -> best language rank -> non-SDH.
    /// </summary>
    public static int SelectBestIndex(
        IReadOnlyList<SubtitleCandidate> candidates,
        IReadOnlyList<string> sources,
        string? originLanguage,
        string targetLanguage)
    {
        int bestIndex = -1;
        (int Forced, int LangRank, int Sdh) bestKey = (int.MaxValue, int.MaxValue, int.MaxValue);

        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (string.IsNullOrWhiteSpace(c.Language))
            {
                continue;
            }

            var norm = LanguageName(c.Language);
            if (!sources.Any(src => src.Equals(norm, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            int forced = c.IsForced ? 1 : 0;
            int rank = LanguageRank(norm, sources, originLanguage, targetLanguage);
            int sdh = c.IsHearingImpaired || (c.Title ?? string.Empty).Contains("SDH", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            var key = (forced, rank, sdh);
            if (bestIndex < 0 || key.CompareTo(bestKey) < 0)
            {
                bestIndex = i;
                bestKey = key;
            }
        }

        return bestIndex;
    }

    private static string? NormalizeAudio(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var trimmed = code.Trim();
        if (trimmed.Equals("und", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("unknown", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var norm = LanguageName(trimmed);
        return LanguageCodes.ContainsKey(norm) ? norm : null;
    }

    private static List<string> NormalizedAudioLanguages(IReadOnlyList<AudioTrackInfo>? audioTracks)
    {
        if (audioTracks is null || audioTracks.Count == 0)
        {
            return [];
        }

        return audioTracks
            .Select(t => NormalizeAudio(t.Language))
            .Where(l => l is not null)
            .Select(l => l!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"[\uAC00-\uD7AF\u1100-\u11FF\u3130-\u318F]")]
    private static partial Regex Hangul();

    [GeneratedRegex(@"[\u3040-\u309F\u30A0-\u30FF]")]
    private static partial Regex Kana();

    [GeneratedRegex(@"[\u4E00-\u9FFF\u3400-\u4DBF]")]
    private static partial Regex Hanzi();

    [GeneratedRegex(@"[\u0E00-\u0E7F]")]
    private static partial Regex ThaiScript();

    [GeneratedRegex(@"[\u0600-\u06FF]")]
    private static partial Regex ArabicScript();

    [GeneratedRegex(@"[\u0900-\u097F]")]
    private static partial Regex Devanagari();

    [GeneratedRegex(@"[\u0400-\u04FF]")]
    private static partial Regex Cyrillic();
}
