namespace PcCompanion.Core.Messaging;

public static class TopicPattern
{
    /// <summary>
    /// "*" her şey, "sensors.*" önek ("sensors." ile başlayan), diğerleri birebir eşleşme.
    /// </summary>
    public static bool Matches(string pattern, string topic)
    {
        if (pattern == "*")
        {
            return true;
        }

        if (pattern.EndsWith(".*", StringComparison.Ordinal))
        {
            return topic.StartsWith(pattern.AsSpan(0, pattern.Length - 1), StringComparison.Ordinal);
        }

        return string.Equals(pattern, topic, StringComparison.Ordinal);
    }
}
