using System.Globalization;

namespace UsageLens.Core.Formatting;

public static class UsageFormatters
{
    /// <summary>
    /// 使用中文「万 / 亿」格式化 Token 数量：
    /// ≥ 1 亿 => X.XX 亿；≥ 100 万 => X,XXX.X 万；≥ 1 万 => XX.XX 万；&lt; 1 万 => 精确整数。
    /// </summary>
    public static string FormatTokens(long tokens)
    {
        if (tokens >= 100_000_000L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 100_000_000.0:F2} 亿");
        }

        if (tokens >= 1_000_000L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 10_000.0:N1} 万");
        }

        if (tokens >= 10_000L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 10_000.0:F2} 万");
        }

        return tokens.ToString("N0", CultureInfo.InvariantCulture);
    }

    public static string FormatTokensCompact(long tokens)
    {
        if (tokens >= 100_000_000L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 100_000_000.0:F2}亿");
        }

        if (tokens >= 10_000L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 10_000.0:F1}万");
        }

        return tokens.ToString("N0", CultureInfo.InvariantCulture);
    }

    public static string FormatPercent(double? pct) =>
        pct.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{pct.Value:F1}%")
            : "—";

    public static string FormatSpeed(double? tokPerSec) =>
        tokPerSec.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{tokPerSec.Value:F1} tok/s")
            : "—";

    public static string FormatDuration(double? seconds)
    {
        if (!seconds.HasValue)
        {
            return "—";
        }

        var sec = seconds.Value;
        if (sec < 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{sec * 1000.0:F0} ms");
        }
        if (sec < 60.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{sec:F2} s");
        }

        var mins = (int)(sec / 60);
        var rem = sec - mins * 60;
        return string.Create(CultureInfo.InvariantCulture, $"{mins}m {rem:F1}s");
    }

    public static string FormatModelDisplayName(string modelKey, string? modelDisplayName, string? responseModel)
    {
        if (!string.IsNullOrWhiteSpace(modelDisplayName))
        {
            return modelDisplayName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(responseModel))
        {
            return responseModel.Trim();
        }

        if (string.IsNullOrWhiteSpace(modelKey) || modelKey.Equals("unknown", StringComparison.OrdinalIgnoreCase))
        {
            return "未知模型";
        }

        var clean = modelKey;
        if (clean.StartsWith("MODEL_GOOGLE_", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["MODEL_GOOGLE_".Length..];
        }
        else if (clean.StartsWith("MODEL_OPENAI_", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["MODEL_OPENAI_".Length..];
        }
        else if (clean.StartsWith("MODEL_", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["MODEL_".Length..];
        }

        return clean.Replace('_', ' ');
    }
}
