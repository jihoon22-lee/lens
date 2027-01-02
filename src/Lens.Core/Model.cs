using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lens.Core;

public static class Wire
{
    public const string Demo = "https://demo.lens.test/index.html";
    public const string FormulaUrl = "https://formula.lens.test/derived";
    public const string PushUrl = "https://push.lens.test/sensor";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 18,
        NumberHandling = JsonNumberHandling.Strict
    };
    public static bool IsWeb(string? url) =>
        url is { Length: > 0 and <= 8192 } && !url.Any(char.IsControl) &&
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" &&
        u.UserInfo == "" && u.Host.Length > 0;
    public static bool SameSite(string a, string b) =>
        IsWeb(a) && IsWeb(b) && new Uri(a).GetLeftPart(UriPartial.Authority)
            .Equals(new Uri(b).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    // A sign-in, consent or error page can have the same site and a familiar layout.
    public static bool SamePage(string a, string b)
    {
        if (!SameSite(a, b))
            return false;
        var original = new Uri(a);
        var current = new Uri(b);
        static string NormalizePath(string path) => path.Length > 1 ? path.TrimEnd('/') : path;
        static string NormalizeFragment(string fragment) => fragment == "#" ? "" : fragment;
        return NormalizePath(original.AbsolutePath) == NormalizePath(current.AbsolutePath) &&
            original.Query == current.Query &&
            NormalizeFragment(original.Fragment) == NormalizeFragment(current.Fragment);
    }
}

public readonly record struct Clip(double X, double Y, double Width, double Height)
{
    public bool Safe() => X >= 0 && Y >= 0 && X < 10_000_000 && Y < 10_000_000 &&
        Width is >= 2 and <= 4096 && Height is >= 2 and <= 4096 && Width * Height <= 6_000_000;
}

public sealed record SemanticFingerprint
{
    public string NearbyLabel { get; init; } = "";
    public string Role { get; init; } = "";
    public string ValuePattern { get; init; } = "";
    public string UnitHint { get; init; } = "";
    public string[] AncestorRoles { get; init; } = [];
    public string SiblingContext { get; init; } = "";
    public string LastKnownText { get; init; } = "";
    public double[] NormBox { get; init; } = [];
    public string DomDigest { get; init; } = "";

    public bool Valid() =>
        NearbyLabel is { Length: <= 120 } && Role is { Length: <= 40 } &&
        ValuePattern is { Length: <= 40 } && UnitHint is { Length: <= 16 } &&
        AncestorRoles is { Length: <= 4 } && AncestorRoles.All(r => r is { Length: <= 40 }) &&
        SiblingContext is { Length: <= 120 } && LastKnownText is { Length: <= 120 } &&
        (NormBox is { Length: 0 } || (NormBox is { Length: 4 } && NormBox.All(v => double.IsFinite(v) && v is >= -0.05 and <= 1.05))) &&
        DomDigest is { Length: <= 32 };
}

public sealed record Anchor
{
    public int V { get; init; } = 1;
    // Missing on legacy anchors. Recheck the available identity evidence on every load.
    public bool? AutoEligible { get; init; }
    [JsonIgnore]
    public bool CanRefresh => AutoEligible != false && (Title.Length > 0 || Label.Length > 0 || Scope.Length > 0 ||
        RowKey.Length > 0 && (Column.Length > 0 || Tag == "tr") || Kind == "list" && Headers.Length > 0 ||
        Tag == "h1" || ShadowHosts.Any(h => h.Contains('[')) ||
        Attrs.Any(pair => pair.Key is "id" or "data-id" or "data-key" or "data-testid" or "aria-label"
            && !string.IsNullOrWhiteSpace(pair.Value)));
    public string Tag { get; init; } = "";
    public string Path { get; init; } = "";
    public Dictionary<string, string> Attrs { get; init; } = [];
    public string Label { get; init; } = "";
    public string Title { get; init; } = "";
    public string RowKey { get; init; } = "";
    public string KeyColumn { get; init; } = "";
    public string Column { get; init; } = "";
    public string[] Headers { get; init; } = [];
    public string ParentId { get; init; } = "";
    public string Scope { get; init; } = "";
    public string[] Classes { get; init; } = [];
    public string[] ShadowHosts { get; init; } = [];
    public bool Numeric { get; init; }
    public string Kind { get; init; } = "value";
    public double[]? Region { get; init; }
    public double[]? Offset { get; init; }
    public int[] Viewport { get; init; } = [1200, 800];
    public SemanticFingerprint? Semantic { get; init; }

    public bool Valid() => V == 1 && Tag is { Length: > 0 and < 60 } && Tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        Path is { Length: <= 4096 } && Attrs is { Count: <= 10 } && Attrs.All(p => p.Key.Length <= 32 && p.Value is { Length: <= 150 }) &&
        Kind is "value" or "area" or "list" && Headers is { Length: <= 30 } &&
        Headers.All(v => v is { Length: <= 250 }) && new[] { Label, Title, RowKey, KeyColumn, Column, ParentId, Scope }.All(v => v is { Length: <= 250 }) &&
        Classes is { Length: <= 3 } && Classes.All(h => h is { Length: > 0 and <= 64 } && !h.Any(char.IsWhiteSpace)) &&
        ShadowHosts is { Length: <= 6 } && ShadowHosts.All(h => h is { Length: > 0 and <= 180 }) &&
        (Region == null || Region is [_, _, > 0, > 0] && Region.All(v => v is >= -0.01 and <= 1.01) &&
            Region[0] + Region[2] <= 1.01 && Region[1] + Region[3] <= 1.01) &&
        (Offset == null || Kind == "area" && Region == null &&
            Offset is [_, _, >= 2 and <= 4096, >= 2 and <= 4096, >= 2, >= 2] &&
            Offset.All(n => n is >= -16384 and <= 16384) && Offset[2] * Offset[3] <= 6_000_000 &&
            Offset[0] < Offset[4] && Offset[1] < Offset[5] && Offset[0] + Offset[2] > 0 && Offset[1] + Offset[3] > 0) &&
        Viewport is [> 0 and <= 16384, > 0 and <= 16384] &&
        (Semantic == null || Semantic.Valid());
}

public enum HealingStatus
{
    None,
    Analyzing,
    ProposalReady,
    Accepted,
    Rejected,
    Unavailable
}

public sealed record HealingCandidate(
    int CandidateIndex,
    Anchor ProposedAnchor,
    Reading PreviewReading,
    double Confidence,
    string Reason,
    string Source)
{
    public bool Valid() =>
        CandidateIndex >= 0 &&
        ProposedAnchor?.Valid() == true &&
        ProposedAnchor.CanRefresh &&
        PreviewReading?.Valid() == true &&
        ProposedAnchor.Kind == PreviewReading.Kind &&
        double.IsFinite(Confidence) && Confidence is >= 0 and <= 1 &&
        Reason is { Length: <= 160 } &&
        Source is "heuristic" or "local-slm";
}

public sealed record HealingProposal(
    Guid WidgetId,
    DateTimeOffset CreatedAt,
    string Url,
    string DomDigest,
    HealingCandidate[] Candidates,
    byte[]? BeforePreview,
    byte[]? AfterPreview,
    string OriginalError,
    HealingStatus Status = HealingStatus.ProposalReady)
{
    public bool Valid() =>
        WidgetId != Guid.Empty &&
        Wire.IsWeb(Url) &&
        DomDigest is { Length: <= 32 } &&
        Enum.IsDefined(Status) &&
        Candidates is { Length: >= 1 and <= 3 } &&
        Candidates.All(c => c?.Valid() == true) &&
        OriginalError is { Length: <= 300 };
}

public sealed record LocalAiOptions
{
    public bool Enabled { get; init; }
    public string Provider { get; init; } = "ollama";
    public string Endpoint { get; init; } = "http://127.0.0.1:11434";
    public string Model { get; init; } = "";
    public int TimeoutSeconds { get; init; } = 15;
    public bool EnableAnchorHealing { get; init; } = true;
    public bool EnableSemanticAlerts { get; init; }

    public static bool IsLoopbackEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 256 || endpoint.Any(char.IsControl))
            return false;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
            return false;
        var host = uri.Host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (host == "localhost")
            return true;
        return System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip);
    }

    public bool Valid() =>
        Provider is "ollama" or "foundry-local" &&
        IsLoopbackEndpoint(Endpoint) &&
        Model is { Length: <= 128 } && !Model.Any(char.IsControl) &&
        TimeoutSeconds is >= 5 and <= 45;
}

public sealed record Reading
{
    public Clip Clip { get; init; }
    public string Kind { get; init; } = "value";
    public string Text { get; init; } = "";
    public string[] Headers { get; init; } = [];
    public string[][] Rows { get; init; } = [];
    public string Caption { get; init; } = "";
    public bool SameContent(Reading other) => Kind == other.Kind && Clip == other.Clip &&
        Text == other.Text && Headers.SequenceEqual(other.Headers) && Rows.Length == other.Rows.Length &&
        Rows.Zip(other.Rows).All(pair => pair.First.SequenceEqual(pair.Second));
    public bool Valid() => Clip.Safe() && Kind is "value" or "area" or "list" &&
        Text is { Length: <= 250 } && Caption is { Length: <= 200 } && Headers is { Length: <= 30 }
        && Headers.All(h => h is { Length: <= 250 }) && Rows is { Length: <= 100 } &&
        Rows.All(row => row is { Length: <= 30 } && row.All(cell => cell is { Length: <= 250 }));
}
public sealed record ImportClip(int Version, string Url, Anchor Anchor, Reading Reading, byte[] Image)
{
    public bool? AutoEligible { get; init; }
    [JsonIgnore]
    public Anchor CheckedTarget => Version == 1 ? Anchor with { AutoEligible = false } : Anchor;
    public bool Valid() => Wire.IsWeb(Url) && Anchor?.Valid() == true && Reading?.Valid() == true &&
        (Version == 1 || Version == 2 && AutoEligible.HasValue && AutoEligible == Anchor.AutoEligible &&
            AutoEligible == Anchor.CanRefresh) &&
        Anchor.Kind == Reading.Kind && Image is { Length: > 24 and <= 6 * 1024 * 1024 } && Image[0] == 137 &&
        Image.AsSpan(1, 3).SequenceEqual("PNG"u8);
}
public sealed record Snapshot(Reading Reading, byte[] Image, byte[] Fingerprint, byte[] Preview, DateTimeOffset Time)
{
    public string ImageHash { get; init; } = "";
    [JsonIgnore]
    public bool HasImage => Image.Length > 0 || ImageHash.Length > 0;
    public string EffectiveHash() => !string.IsNullOrEmpty(ImageHash)
        ? ImageHash
        : Image.Length > 0 ? ComputeHash(Image) : "";
    public Snapshot WithoutImage() => Image.Length == 0 ? this : this with { Image = [], ImageHash = EffectiveHash() };
    public static string ComputeHash(byte[] bytes) =>
        bytes.Length == 0 ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
}

public enum AlertType
{
    None, Change, Appears, Disappears, AtMost, AtLeast, NewRow,
    Increase, Decrease, DeltaAtLeast, PercentChange, RowRemoved, Anomaly
}
public enum VisualSensitivity
{
    Normal, High, Low
}
public enum AlertCombinator
{
    None, And, Or
}
public enum AlertPriority
{
    Normal, Silent
}
public sealed record SemanticAlertConfig
{
    public bool Enabled { get; init; }
    public string Prompt { get; init; } = "";
    public double MinConfidence { get; init; } = 0.75;
    public bool SummarizeChanges { get; init; } = true;

    public bool Valid() =>
        Prompt is { Length: <= 240 } && !Prompt.Any(char.IsControl) &&
        double.IsFinite(MinConfidence) && MinConfidence is >= 0.5 and <= 1.0;
}
public sealed record AlertClause(AlertType Mode = AlertType.None, string Term = "");
public sealed record Alert(AlertType Mode = AlertType.None, string Term = "", int Consecutive = 1, int CooldownMinutes = 0,
    VisualSensitivity Sensitivity = VisualSensitivity.Normal,
    string TargetRowKey = "", string TargetColumn = "",
    AlertCombinator Combinator = AlertCombinator.None, AlertClause? Secondary = null,
    AlertPriority Priority = AlertPriority.Normal, SemanticAlertConfig? Semantic = null,
    string[]? ChannelIds = null)
{
    [JsonIgnore]
    public bool HasCellTarget => TargetRowKey.Length > 0 && TargetColumn.Length > 0;
}
public sealed record AlertProgress(Alert Rule, int Hits, DateTimeOffset Since, string[] NewKeys);
public enum SourceKind
{
    Web,
    Json,
    Feed,
    Formula,
    Push,
    WebMcp
}
public sealed record WebMcpSource
{
    public string ToolName { get; init; } = "";
    public string ArgumentsJson { get; init; } = "{}";
    public string Pointer { get; init; } = "/";
    public string Fields { get; init; } = "";
    public bool RequireReadOnlyHint { get; init; } = true;

    public bool Valid() =>
        RequireReadOnlyHint &&
        ToolName is { Length: > 0 and <= 128 } &&
        !WebMcpPolicy.ContainsMutatingVerb(ToolName) &&
        ArgumentsJson is { Length: >= 2 and <= 1024 } &&
        Pointer is { Length: <= 512 } && (Pointer.Length == 0 || Pointer.StartsWith('/')) &&
        Fields is { Length: <= 256 };
}
public sealed record FormulaSource
{
    public string Expression { get; init; } = "";
    public Dictionary<string, Guid> Bindings { get; init; } = [];
    public string Unit { get; init; } = "";

    public bool Valid() =>
        Expression is { Length: > 0 and <= 512 } && !Expression.Any(char.IsControl) &&
        Bindings is { Count: <= 16 } &&
        Bindings.All(p => p.Key is { Length: > 0 and <= 32 } &&
            p.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
            p.Value != Guid.Empty) &&
        Unit is { Length: <= 16 } && !Unit.Any(char.IsControl);
}
public sealed record FeedSource
{
    public string Pointer { get; init; } = "";
    public string Fields { get; init; } = "";
    public bool Valid() =>
        Pointer is { Length: <= 512 } &&
        (Pointer.Length == 0 || Pointer.StartsWith('/')) &&
        Fields is { Length: <= 256 };
}
public enum BatteryPolicy
{
    Normal,
    SlowOnBattery,
    PauseOnBattery
}
public enum CardStyle
{
    Default,
    Minimal,
    Glass
}
public sealed record ActiveSchedule
{
    public bool Enabled { get; init; }
    public int DaysMask { get; init; } = 0x7F;
    public TimeOnly From { get; init; } = new(9, 0);
    public TimeOnly Until { get; init; } = new(18, 0);
    public bool Valid() => !Enabled || DaysMask is >= 1 and <= 0x7F;
    public bool IsActive(DateTime localTime)
    {
        if (!Enabled)
            return true;
        var bit = 1 << (int)localTime.DayOfWeek;
        var t = TimeOnly.FromDateTime(localTime);
        if (From == Until)
            return (DaysMask & bit) != 0;
        if (From < Until)
            return (DaysMask & bit) != 0 && t >= From && t < Until;
        var prevBit = 1 << (((int)localTime.DayOfWeek + 6) % 7);
        return ((DaysMask & bit) != 0 && t >= From) || ((DaysMask & prevBit) != 0 && t < Until);
    }
    public DateTimeOffset? NextStart(DateTimeOffset afterUtc, TimeZoneInfo? tz = null)
    {
        if (!Enabled || DaysMask is <= 0 or > 0x7F)
            return afterUtc;
        var zone = tz ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(afterUtc, zone).DateTime;
        if (IsActive(local))
            return afterUtc;
        for (int offset = 0; offset <= 7; offset++)
        {
            var day = local.Date.AddDays(offset);
            var bit = 1 << (int)day.DayOfWeek;
            if ((DaysMask & bit) == 0)
                continue;
            var startLocal = day.Add(From.ToTimeSpan());
            if (startLocal <= local)
                continue;
            if (zone.IsInvalidTime(startLocal))
                startLocal = startLocal.AddHours(1);
            return new DateTimeOffset(startLocal, zone.GetUtcOffset(startLocal)).ToUniversalTime();
        }
        return null;
    }
}
public sealed record WidgetStyle
{
    public CardStyle Card { get; init; } = CardStyle.Default;
    public bool ShowHeader { get; init; }
    public string Accent { get; init; } = "";
    public bool LockAspect { get; init; }
    public bool Valid() => Enum.IsDefined(Card) && Accent is "" or "teal" or "blue" or "amber" or "rose" or "violet" or "slate";
}
public sealed record WidgetPlacement(Guid WidgetId, int X, int Y, int Width, int Height, double Dpi, bool Hidden, bool Top, double Opacity)
{
    public bool Valid() => WidgetId != Guid.Empty && X is >= -200000 and <= 200000 && Y is >= -200000 and <= 200000 &&
        Width is >= 100 and <= 16384 && Height is >= 60 and <= 16384 && Dpi is >= 48 and <= 960 && Opacity is >= 0.3 and <= 1;
}
public sealed record LayoutPreset(string Name, WidgetPlacement[] Items)
{
    public bool Valid() => !string.IsNullOrWhiteSpace(Name) && Name.Length <= 40 && Items is { Length: <= 200 } && Items.All(i => i?.Valid() == true);
}
public sealed record Options
{
    public string Theme { get; init; } = "system";
    public string[] PausedGroups { get; init; } = [];
    public string[] HiddenGroups { get; init; } = [];
    public bool Quiet { get; init; }
    public TimeOnly QuietFrom { get; init; } = new(22, 0);
    public TimeOnly QuietUntil { get; init; } = new(8, 0);
    public uint HotkeyModifiers { get; init; } = 0x0003;
    public uint HotkeyKey { get; init; } = 0x4C;
    public string[] RecentUrls { get; init; } = [];
    public BatteryPolicy Battery { get; init; } = BatteryPolicy.Normal;
    public bool AllowPrivateFeeds { get; init; }
    public string RssHubBaseUrl { get; init; } = "";
    public LocalAiOptions LocalAi { get; init; } = new();
    public bool McpEnabled { get; init; }
    public bool PushEnabled { get; init; }
    public int PushHttpPort { get; init; }
    public string IciExecutablePath { get; init; } = "";
    public NotificationChannelConfig[] NotificationChannels { get; init; } = [];
    public string[] DockedGroups { get; init; } = [];
    public string[] AttentionSortGroups { get; init; } = [];
    public Dictionary<string, SavedRect>? BoardLayouts { get; init; }
    public LayoutPreset[] Presets { get; init; } = [];
    public bool IsQuiet(TimeOnly now) => Quiet && (QuietFrom < QuietUntil
        ? now >= QuietFrom && now < QuietUntil : now >= QuietFrom || now < QuietUntil);
}
public sealed record SavedRect(int X, int Y, int Width, int Height, double Dpi)
{
    public bool Valid() => X is >= -200000 and <= 200000 && Y is >= -200000 and <= 200000 &&
        Width is >= 100 and <= 16384 && Height is >= 60 and <= 16384 && Dpi is >= 48 and <= 960;
}

public sealed record Position
{
    // Native screen pixels. Restored against the current monitor work areas.
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; } = 360;
    public int Height { get; init; } = 220;
    public double Dpi { get; init; } = 96;
    public bool Placed { get; init; }
    public bool Top { get; init; }
    public bool Locked { get; init; }
    public bool PassThrough { get; init; }
    public bool Hidden { get; init; }
    public double Opacity { get; init; } = 1;
    public double Zoom { get; init; } = 1;
    public Dictionary<string, SavedRect>? MonitorLayouts { get; init; }

    public Position ForTopology(string? topology)
    {
        if (string.IsNullOrEmpty(topology) || MonitorLayouts == null ||
            !MonitorLayouts.TryGetValue(topology, out var saved) || !saved.Valid())
            return this;
        return this with
        {
            Placed = true,
            X = saved.X,
            Y = saved.Y,
            Width = saved.Width,
            Height = saved.Height,
            Dpi = saved.Dpi
        };
    }

    public Position RememberTopology(string? topology)
    {
        if (string.IsNullOrEmpty(topology) || !Placed)
            return this;
        var next = MonitorLayouts == null
            ? new Dictionary<string, SavedRect>(StringComparer.Ordinal)
            : new Dictionary<string, SavedRect>(MonitorLayouts, StringComparer.Ordinal);
        next[topology] = new SavedRect(X, Y, Width, Height, Dpi);
        if (next.Count > 12)
        {
            var drop = next.Keys.First(k => k != topology);
            next.Remove(drop);
        }
        return this with { MonitorLayouts = next };
    }

    public bool Equals(Position? other) =>
        other is not null && X == other.X && Y == other.Y && Width == other.Width && Height == other.Height &&
        Dpi.Equals(other.Dpi) && Placed == other.Placed && Top == other.Top && Locked == other.Locked &&
        PassThrough == other.PassThrough && Hidden == other.Hidden && Opacity.Equals(other.Opacity) &&
        Zoom.Equals(other.Zoom) && SameLayouts(MonitorLayouts, other.MonitorLayouts);

    public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height, Dpi, Placed, Top, Locked);

    static bool SameLayouts(Dictionary<string, SavedRect>? a, Dictionary<string, SavedRect>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.Count != b.Count)
            return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var other) || v != other)
                return false;
        return true;
    }
}

public sealed record Widget
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public string Group { get; init; } = "";
    public required string Url { get; init; }
    public SourceKind Source { get; init; } = SourceKind.Web;
    public FeedSource? Feed { get; init; }
    public FormulaSource? Formula { get; init; }
    public PushSourceConfig? Push { get; init; }
    public WebMcpSource? WebMcp { get; init; }
    public bool ExposeToMcp { get; init; }
    public required Anchor Target { get; init; }
    public int Interval { get; init; } = 5;
    public bool ManualOnly { get; init; }
    [JsonIgnore]
    public bool DirectOnly => Source == SourceKind.Web ? (ManualOnly || !Target.CanRefresh) : Source is not (SourceKind.Formula or SourceKind.Push) && ManualOnly;
    public bool Paused { get; init; }
    public DateTimeOffset? RemovedAt { get; init; }
    public bool Compact { get; init; }
    public int[] Columns { get; init; } = [];
    public string[] RowKeys { get; init; } = [];
    public int Limit { get; init; } = 8;
    public Alert Rule { get; init; } = new();
    public Position Layout { get; init; } = new();
    public ActiveSchedule? ActiveHours { get; init; }
    public WidgetStyle Style { get; init; } = new();

    static bool ValidClause(AlertType mode, string term) =>
        Enum.IsDefined(mode) && term is { Length: <= 128 } &&
        (mode is not (AlertType.AtLeast or AlertType.AtMost) || Comparison.Number(term) is not null) &&
        (mode is not (AlertType.DeltaAtLeast or AlertType.PercentChange) || Comparison.Number(term) is > 0) &&
        (mode is not (AlertType.Appears or AlertType.Disappears) || !string.IsNullOrWhiteSpace(term));

    public void Check()
    {
        if (!Wire.IsWeb(Url) || !Enum.IsDefined(Source) || Target?.Valid() != true || string.IsNullOrWhiteSpace(Name)
            || (Source == SourceKind.Json && (Feed?.Valid() != true || Feed.Pointer.Length == 0))
            || (Source == SourceKind.Feed && ((Feed != null && !Feed.Valid()) || Target.Kind != "list"))
            || (Source == SourceKind.Formula && (Formula?.Valid() != true || Target.Kind != "value"))
            || (Source == SourceKind.Push && (Push?.Valid() != true || Target.Kind is not ("value" or "list")))
            || (Source == SourceKind.WebMcp && (WebMcp?.Valid() != true || Target.Kind is not ("value" or "list")))
            || (Rule.ChannelIds != null && (Rule.ChannelIds.Length > 12 || Rule.ChannelIds.Any(c => c is not { Length: > 0 and <= 32 })))
            || Name.Length > 180 || Group is not { Length: <= 60 } || Id == Guid.Empty ||
            Interval is < 1 or > 1440 || Limit is < 1 or > 100 || Columns is not { Length: <= 30 }
            || RowKeys is not { Length: <= 100 } || RowKeys.Any(s => s is not { Length: > 0 and <= 250 }) ||
            Columns.Any(x => x < 0 || x >= 30) || Rule is null || !ValidClause(Rule.Mode, Rule.Term) ||
            (Rule.Semantic != null && !Rule.Semantic.Valid()) ||
            !Enum.IsDefined(Rule.Sensitivity) || !Enum.IsDefined(Rule.Combinator) || !Enum.IsDefined(Rule.Priority) ||
            Rule.Consecutive is < 1 or > 10 || Rule.CooldownMinutes is < 0 or > 1440 ||
            Rule.TargetRowKey is not { Length: <= 250 } || Rule.TargetColumn is not { Length: <= 250 } ||
            (Rule.TargetRowKey.Length > 0) != (Rule.TargetColumn.Length > 0) ||
            (Rule.HasCellTarget && (Target.Kind != "list" || Rule.Mode is AlertType.NewRow or AlertType.RowRemoved)) ||
            (Rule.Combinator != AlertCombinator.None && (Rule.Mode == AlertType.None || Rule.Secondary is null ||
                Rule.Secondary.Mode == AlertType.None || !ValidClause(Rule.Secondary.Mode, Rule.Secondary.Term) ||
                (Rule.HasCellTarget && Rule.Secondary.Mode is AlertType.NewRow or AlertType.RowRemoved)))
            || (ActiveHours != null && !ActiveHours.Valid())
            || Style is null || !Style.Valid()
            || Layout is not
            {
                Width: >= 100 and <= 16384, Height: >= 60 and <= 16384, Dpi: >= 48 and <= 960,
                Opacity: >= 0.3 and <= 1, Zoom: >= 0.25 and <= 4, X: >= -200000 and <= 200000, Y: >= -200000 and <= 200000
            }
            || (Layout.MonitorLayouts != null && (Layout.MonitorLayouts.Count > 12 ||
                Layout.MonitorLayouts.Any(pair => pair.Key is not { Length: > 0 and <= 64 } || pair.Value?.Valid() != true))))
            throw new InvalidDataException("위젯 설정을 확인하세요. 이름, 갱신 주기, 알림 조건이 올바른지 확인해 주세요.");
    }
}

public enum ErrorKind
{
    None,
    Network,
    AuthRequired,
    TargetMissing,
    TargetAmbiguous,
    SchemaChanged,
    BrowserFailed,
    Storage
}

public sealed record Observation
{
    public Snapshot? Last { get; init; }
    public DateTimeOffset? Attempted { get; init; }
    public string Error { get; init; } = "";
    public ErrorKind FailureKind { get; init; } = ErrorKind.None;
    public int NetworkFailures { get; init; }
    public DateTimeOffset? MissedFrom { get; init; }
    public DateTimeOffset? MissedUntil { get; init; }
    public string[] Added { get; init; } = [];
    public AlertProgress? Pending { get; init; }
    public DateTimeOffset? LastAlert { get; init; }
    public DateTimeOffset? MutedUntil { get; init; }
    public decimal[] Trend { get; init; } = [];
}
public sealed record History(Guid WidgetId, DateTimeOffset Time, string Before, string After,
    byte[]? BeforePreview, byte[]? AfterPreview, bool Alert)
{
    public string Summary { get; init; } = "";
    public DateTimeOffset? AlertedAt { get; init; }
}
public sealed record Assessment(Observation Observation, History? Change, bool Notify, DateTimeOffset? ConfirmSince = null, decimal? MetricValue = null);
