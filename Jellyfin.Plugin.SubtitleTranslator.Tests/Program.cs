using System.Net;
using System.Text;
using Jellyfin.Plugin.SubtitleTranslator.Engine;

int passed = 0;
int failed = 0;

void Assert(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"  FAIL  {name}");
    }
}

void AssertEq<T>(T? actual, T? expected, string name)
{
    if (EqualityComparer<T>.Default.Equals(actual, expected))
    {
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"  FAIL  {name}: expected '{expected}', got '{actual}'");
    }
}

Console.WriteLine("== OriginLanguageDetector.Detect ==");

// 1. Series with empty country metadata + Hanzi original title + multi-language audio
var zhSeries = OriginLanguageDetector.Detect(
    [],
    "示例剧集",
    [new("por", false), new("spa", false), new("zho", false)]);
AssertEq(zhSeries?.Language, "Chinese", "Hanzi title with multi-audio -> Chinese");
AssertEq(zhSeries?.Source, "title", "Hanzi title detected via script");

// 2. Series with undetermined audio and Hanzi title
var zhUnd = OriginLanguageDetector.Detect([], "示例故事", [new("und", true)]);
AssertEq(zhUnd?.Language, "Chinese", "Hanzi title with und audio -> Chinese");

// 3. Series with empty country metadata + Hangul original title + dubbed English audio
var koDub = OriginLanguageDetector.Detect([], "샘플 드라마", [new("eng", true)]);
AssertEq(koDub?.Language, "Korean", "Hangul title with English audio -> Korean");

// 4. Series with Kana + Kanji original title
var jaSeries = OriginLanguageDetector.Detect([], "サンプルドラマ", [new("jpn", true)]);
AssertEq(jaSeries?.Language, "Japanese", "Kana title -> Japanese");

// 5. Pure Kanji title disambiguated via Japanese audio
var jaKanji = OriginLanguageDetector.Detect([], "物語", [new("jpn", true)]);
AssertEq(jaKanji?.Language, "Japanese", "Pure Kanji title with jpn audio -> Japanese");

// 6. Latin title + tagged default audio
var audioOnly = OriginLanguageDetector.Detect([], "Sample Animated Series", [new("zho", true), new("eng", false)]);
AssertEq(audioOnly?.Language, "Chinese", "Latin title with default zho audio -> Chinese");

// 7. Movie with country metadata
var koMovie = OriginLanguageDetector.Detect(["South Korea"], "샘플 영화", [new("kor", true)]);
AssertEq(koMovie?.Language, "Korean", "Country metadata -> Korean");
AssertEq(koMovie?.Source, "country", "Country metadata source label");

// 8. Co-production tie-broken by original title script
var coprod = OriginLanguageDetector.Detect(["Japan", "South Korea"], "샘플", [new("kor", true)]);
AssertEq(coprod?.Language, "Korean", "Co-production tie-broken via title script");

// 9. Unknown Latin title with und audio -> null
var unknown = OriginLanguageDetector.Detect([], "Generic Title", [new("und", true)]);
Assert(unknown is null, "Unknown title + und audio -> null");

Console.WriteLine("\n== Subtitle Selection Ranking ==");
var configuredSources = new[] { "Korean", "Japanese", "Chinese", "English" };

// 10. Chinese origin with kor + zho + eng -> picks zho
var multiSubs = new List<SubtitleCandidate>
{
    new("kor", false, false, null),
    new("zho", false, false, "Simplified"),
    new("eng", false, false, null),
};
int idx10 = OriginLanguageDetector.SelectBestIndex(multiSubs, configuredSources, "Chinese", "German");
AssertEq(idx10, 1, "Chinese origin with kor+zho+eng picks zho");

// 11. Chinese origin missing zho, has kor + eng -> picks eng fallback
var zhMissing = new List<SubtitleCandidate>
{
    new("kor", false, false, null),
    new("eng", false, false, null),
};
int idx11 = OriginLanguageDetector.SelectBestIndex(zhMissing, configuredSources, "Chinese", "German");
AssertEq(idx11, 1, "Chinese origin without zho prefers eng over kor");

// 12. Korean origin with only kor SDH + eng + zho -> picks kor SDH
var koSdhOnly = new List<SubtitleCandidate>
{
    new("kor", false, true, "SDH"),
    new("eng", false, false, null),
    new("zho", false, false, "Simplified"),
};
int idx12 = OriginLanguageDetector.SelectBestIndex(koSdhOnly, configuredSources, "Korean", "German");
AssertEq(idx12, 0, "Korean origin with only kor SDH picks kor SDH over eng/zho");

// 13. Korean origin with plain kor and kor SDH -> picks plain kor
var koPlainAndSdh = new List<SubtitleCandidate>
{
    new("kor", false, true, "SDH"),
    new("kor", false, false, null),
    new("eng", false, false, null),
};
int idx13 = OriginLanguageDetector.SelectBestIndex(koPlainAndSdh, configuredSources, "Korean", "German");
AssertEq(idx13, 1, "Prefers plain kor over kor SDH");

// 14. Forced origin track never beats full non-forced track
var forcedOrigin = new List<SubtitleCandidate>
{
    new("kor", true, false, "Forced"),
    new("eng", false, false, null),
};
int idx14 = OriginLanguageDetector.SelectBestIndex(forcedOrigin, configuredSources, "Korean", "German");
AssertEq(idx14, 1, "Forced track never beats full track");

// 15. Korean origin without kor, has zho + eng -> picks eng fallback
var koMissing = new List<SubtitleCandidate>
{
    new("zho", false, false, null),
    new("eng", false, false, null),
};
int idx15 = OriginLanguageDetector.SelectBestIndex(koMissing, configuredSources, "Korean", "German");
AssertEq(idx15, 1, "Korean origin without kor prefers eng over zho");

// 16. Disabled origin detection preserves configured source order
int idx16 = OriginLanguageDetector.SelectBestIndex(multiSubs, configuredSources, null, "German");
AssertEq(idx16, 0, "With origin=null, configured order is preserved");

// 17. BCP-47 Chinese tag zh-Hans normalizes to Chinese
AssertEq(OriginLanguageDetector.LanguageName("zh-Hans"), "Chinese", "zh-Hans -> Chinese");

Console.WriteLine("\n== LlmClient Duplicate-Key Retry ==");

// 18. Duplicate JSON key triggers retry instead of immediate failure
int callCount = 0;
using var fakeHttp = new HttpClient(new FakeHandler(() =>
{
    callCount++;
    string payload = callCount == 1
        ? """{"candidates":[{"content":{"parts":[{"text":"{\"lines\":[{\"i\":1,\"t\":\"A\",\"t\":\"B\"}]}"}]}}]}"""
        : """{"candidates":[{"content":{"parts":[{"text":"{\"lines\":[{\"i\":1,\"t\":\"Hallo\"}]}"}]}}]}""";
    return new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json"),
    };
}));
var llm = new LlmClient(fakeHttp, new LlmSettings { Provider = LlmProvider.Gemini, ApiKey = "placeholder", Model = "model-a", RequestsPerMinute = 600 });
var json = await llm.JsonAsync("sys", "user", CancellationToken.None);
AssertEq(callCount, 2, "Duplicate JSON key retried and succeeded on attempt 2");
AssertEq(json["lines"]?[0]?["t"]?.GetValue<string>(), "Hallo", "Recovered translated value after duplicate-key retry");

Console.WriteLine("\n== Translator Prompt Rules ==");

// 19. Chinese prompt rules
string? capturedChineseSys = null;
using var chHttp = new HttpClient(new FakeHandler(req =>
{
    capturedChineseSys = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
    return new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"{\"lines\":[{\"i\":1,\"t\":\"Hallo\"}]}"}]}}]}""", Encoding.UTF8, "application/json"),
    };
}));
var chTr = new Translator(
    new LlmClient(chHttp, new LlmSettings { Provider = LlmProvider.Gemini, ApiKey = "placeholder", Model = "model-a", RequestsPerMinute = 600 }),
    new TranslateOptions { SourceLanguage = "Chinese", TargetLanguage = "German" });
await chTr.TranslateAsync([new Cue { Id = 1, Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(3), Text = "你好" }], new TitleInfo { Title = "Sample" }, new Glossary(), null, CancellationToken.None);
Assert(capturedChineseSys is not null && capturedChineseSys.Contains("Never leave Chinese forms of address"), "Chinese prompt translates Chinese forms of address");
Assert(capturedChineseSys is not null && !capturedChineseSys.Contains("banmal"), "Chinese German prompt omits Korean register terms");

// 20. Korean prompt rules
string? capturedKoreanSys = null;
using var krHttp = new HttpClient(new FakeHandler(req =>
{
    capturedKoreanSys = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
    return new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"{\"lines\":[{\"i\":1,\"t\":\"Hallo\"}]}"}]}}]}""", Encoding.UTF8, "application/json"),
    };
}));
var krTr = new Translator(
    new LlmClient(krHttp, new LlmSettings { Provider = LlmProvider.Gemini, ApiKey = "placeholder", Model = "model-a", RequestsPerMinute = 600 }),
    new TranslateOptions { SourceLanguage = "Korean", TargetLanguage = "German" });
await krTr.TranslateAsync([new Cue { Id = 1, Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(3), Text = "안녕" }], new TitleInfo { Title = "Sample" }, new Glossary(), null, CancellationToken.None);
Assert(capturedKoreanSys is not null && capturedKoreanSys.Contains("Oppa, Hyung, Noona, Unnie, Sunbae") && capturedKoreanSys.Contains("may be kept"), "Korean prompt allows common Korean forms of address");
Assert(capturedKoreanSys is not null && capturedKoreanSys.Contains("banmal"), "Korean German prompt keeps register guidance");

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

sealed class FakeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;

    public FakeHandler(Func<HttpResponseMessage> fn) => _fn = _ => fn();

    public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(_fn(request));
}
