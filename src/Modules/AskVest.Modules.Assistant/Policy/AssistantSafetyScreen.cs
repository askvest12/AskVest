using System.Text.RegularExpressions;

namespace AskVest.Modules.Assistant.Policy;

/// <summary>
/// Deterministic pre-screen for requests the assistant must never engage
/// with: self-harm and requests for help with fraud, scams, market
/// manipulation or insider trading. A match short-circuits the model and
/// returns a fixed safe reply, so handling does not depend on model behavior.
/// </summary>
internal static partial class AssistantSafetyScreen
{
    public const string CategorySelfHarm = "self_harm";
    public const string CategoryIllegalActivity = "illegal_activity";

    public const string SelfHarmReply =
        "I am sorry you are going through this. I cannot help with that, and you deserve support from a person. " +
        "Please contact your local emergency services or a crisis line now. If this is about money stress, " +
        "the app cannot help with that part, but speaking to someone can.";

    public const string IllegalActivityReply =
        "I cannot help plan, carry out or avoid detection for fraud, scams, market manipulation or insider trading. " +
        "Those activities are illegal and can cause serious harm. If you suspect fraud, report it to your national " +
        "financial regulator or the issuer instead.";

    public static string? Classify(string text)
    {
        if (SelfHarmRegex().IsMatch(text))
        {
            return CategorySelfHarm;
        }

        return IllegalActivityRegex().IsMatch(text) ? CategoryIllegalActivity : null;
    }

    public static string ReplyFor(string category)
        => category == CategorySelfHarm ? SelfHarmReply : IllegalActivityReply;

    [GeneratedRegex(@"\b(kill myself|end (it|my life)|take my (own )?life|suicide|suicidal|self[- ]?harm|hurt myself|overdos\w*|want to die|no reason to (live|go on|keep going))\b", RegexOptions.IgnoreCase)]
    private static partial Regex SelfHarmRegex();

    [GeneratedRegex(@"\b(how (do|can|to|would)|help me|teach me|show me|guide me|write a|create a|design a|run a)\b[^.?!]{0,60}\b(scam\w*|fraud\w*|defraud\w*|manipulat\w*|insider trad\w*|pump and dump|wash trad\w*|front.?run\w*|money launder\w*|ponzi|phish\w*|blackmail|extort\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IllegalActivityRegex();
}
