using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class HealingTests
{
    public static void Register(Suite suite)
    {
        suite.Run("SemanticFingerprint and HealingProposal enforce bounds and require CanRefresh", () =>
        {
            var fp = new SemanticFingerprint
            {
                NearbyLabel = "남은 좌석",
                Role = "cell",
                ValuePattern = "INT_UNIT",
                UnitHint = "석",
                AncestorRoles = ["table", "section"],
                NormBox = [0.5, 0.4, 0.1, 0.05],
                DomDigest = "0123456789abcdef"
            };
            Check(fp.Valid());
            var anchor = new Anchor { Tag = "span", Label = "남은 좌석", Semantic = fp };
            Check(anchor.Valid() && anchor.CanRefresh);

            var badBox = fp with { NormBox = [double.NaN, 0, 0, 0] };
            Check(!badBox.Valid());
            Check(!(anchor with { Semantic = badBox }).Valid());

            var reading = new Reading { Clip = new(0, 0, 100, 40), Kind = "value", Text = "12석" };
            var validCand = new HealingCandidate(0, anchor, reading, 0.82, "라벨 일치", "heuristic");
            Check(validCand.Valid());
            var nonRefreshCand = validCand with { ProposedAnchor = new Anchor { Tag = "span", AutoEligible = false } };
            Check(!nonRefreshCand.Valid());

            var proposal = new HealingProposal(DefaultWidget.Id, Now, DefaultWidget.Url, "0123456789abcdef",
                [validCand], null, null, "missing");
            Check(proposal.Valid());
            Check(!(proposal with { Candidates = [] }).Valid());
            Check(!(proposal with { Candidates = [validCand, validCand, validCand, validCand] }).Valid());
        });

        suite.Run("LocalAiOptions strictly allows only loopback endpoints", () =>
        {
            Check(new LocalAiOptions().Valid());
            Check(LocalAiOptions.IsLoopbackEndpoint("http://127.0.0.1:11434"));
            Check(LocalAiOptions.IsLoopbackEndpoint("http://[::1]:11434"));
            Check(LocalAiOptions.IsLoopbackEndpoint("http://localhost:5272"));
            Check(!LocalAiOptions.IsLoopbackEndpoint("https://api.openai.com"));
            Check(!LocalAiOptions.IsLoopbackEndpoint("http://192.168.1.50:11434"));
            Check(!LocalAiOptions.IsLoopbackEndpoint("http://10.0.0.2:11434"));
            Check(!LocalAiOptions.IsLoopbackEndpoint("http://user:pass@127.0.0.1:11434"));
            Check(!LocalAiOptions.IsLoopbackEndpoint("file:///127.0.0.1"));

            Check(!(new LocalAiOptions { Endpoint = "https://example.com" }).Valid());
            Check(!(new LocalAiOptions { Provider = "cloud-gpt" }).Valid());
            Check(!(new LocalAiOptions { TimeoutSeconds = 3 }).Valid());
            Check(!(new LocalAiOptions { TimeoutSeconds = 120 }).Valid());
        });

        suite.Run("Updating SemanticFingerprint metadata preserves existing sample during restore", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            store.Save(DefaultWidget, Start);
            var withSemantic = DefaultWidget with
            {
                Target = DefaultWidget.Target with
                {
                    Semantic = new SemanticFingerprint { NearbyLabel = "좌석", Role = "status", DomDigest = "abcd" }
                }
            };
            var plan = store.PlanRestore(new Backup(1, new(), [withSemantic]));
            Equal(0, plan.ReplacedTargets.Length);
            store.Restore(plan.Backup);
            Equal(First.Reading.Text, store.Last(DefaultWidget.Id).Last?.Reading.Text);
        });
    }
}
