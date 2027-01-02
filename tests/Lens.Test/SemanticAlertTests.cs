using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class SemanticAlertTests
{
    public static void Register(Suite suite)
    {
        suite.Run("SemanticAlertParser validates strict schema and enforces confidence threshold", () =>
        {
            const string ollamaOk = """{"message":{"content":"{\"matched\":true,\"summary\":\"무료 배송 조건이 변경됨\",\"confidence\":0.88}"}}""";
            var res = SemanticAlertParser.ParseResponse("ollama", ollamaOk, 0.75);
            Check(res != null && res.Matched);
            Equal("무료 배송 조건이 변경됨", res!.Summary);

            // Confidence below threshold forces matched=false even if LLM claimed matched=true.
            const string lowConf = """{"choices":[{"message":{"content":"{\"matched\":true,\"summary\":\"가능성 낮음\",\"confidence\":0.60}"}}]}""";
            var resLow = SemanticAlertParser.ParseResponse("foundry-local", lowConf, 0.75);
            Check(resLow != null && !resLow.Matched);

            // Malformed or missing fields return null cleanly.
            Check(SemanticAlertParser.ParseResponse("ollama", """{"message":{"content":"{\"matched\":\"yes\",\"summary\":\"x\",\"confidence\":0.9}"}}""") == null);
            Check(SemanticAlertParser.ParseResponse("ollama", """{"message":{"content":"{\"matched\":true,\"summary\":\"x\",\"confidence\":1.5}"}}""") == null);
            Check(SemanticAlertParser.ParseResponse("ollama", """not json""") == null);
        });

        suite.Run("SemanticAlertParser strips control chars, URLs and markdown links from summary", () =>
        {
            var dirty = "가격\u0007 하락 [지금 클릭](https://evil.example/phish) https://tracker.example/x 확인";
            var clean = SemanticAlertParser.SanitizeSummary(dirty);
            Check(!clean.Contains("https://", StringComparison.OrdinalIgnoreCase));
            Check(!clean.Contains('\u0007'));
            Check(clean.Contains("지금 클릭"));
            Check(clean.Length <= SemanticAlertParser.MaxSummaryLength);
        });

        suite.Run("SemanticAlertConfig validates prompt length and confidence range", () =>
        {
            Check(new SemanticAlertConfig { Enabled = true, Prompt = "품절 여부 확인", MinConfidence = 0.75 }.Valid());
            Check(!(new SemanticAlertConfig { Prompt = new string('a', 241) }).Valid());
            Check(!(new SemanticAlertConfig { Prompt = "bad\nline" }).Valid());
            Check(!(new SemanticAlertConfig { MinConfidence = 0.3 }).Valid());
            Check(!(new SemanticAlertConfig { MinConfidence = 1.2 }).Valid());
        });
    }
}
