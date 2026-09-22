using System.Text.RegularExpressions;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>悬浮窗上的两行英雄。</summary>
public readonly record struct OverlayHeroLine(string Name, string Detail);

/// <summary>把强化建议收成悬浮窗上的一行行动。</summary>
public static class OverlayBrief
{
    public static string ActionText(EnhanceAdviceResult result, int enhanceLevel)
    {
        var text = result.Text ?? string.Empty;
        if (text.Contains("可作过渡", StringComparison.Ordinal))
            return NextEnhance(enhanceLevel) is int transitional ? $"过渡强化 +{transitional}" : "过渡强化";
        if (text.Contains("不转换", StringComparison.Ordinal))
            return result.Advice == EnhanceAdvice.Reforge ? "建议重铸" : "建议保留";
        if (text.Contains("转换", StringComparison.Ordinal) && result.Advice == EnhanceAdvice.Keep)
            return "保留(转换)";
        if (text.Contains("转换", StringComparison.Ordinal) && result.Advice == EnhanceAdvice.Reforge)
            return "重铸(转换)";

        return result.Advice switch
        {
            EnhanceAdvice.Continue when NextEnhance(enhanceLevel) is int next => $"继续强化 +{next}",
            EnhanceAdvice.Continue => "继续强化",
            EnhanceAdvice.GambleSpeed => "继续赌速度",
            EnhanceAdvice.Keep => "建议保留",
            EnhanceAdvice.Reforge => "建议重铸",
            EnhanceAdvice.GiveUp or EnhanceAdvice.GiveUpFixedMain => "建议放弃",
            _ => "等待识别",
        };
    }

    public static string ScoreLine(double actual, double? reforge)
        => reforge is double value ? $"{actual:0.#} / 重铸 {value:0.#}" : $"{actual:0.#}";

    /// <summary>悬浮窗右键“复制装备属性”使用的纯文本，不含识别调试原文。</summary>
    public static string FormatGear(EquipmentInfo info, string? action)
    {
        var actual = EquipmentScoreCalculator.Calculate(info.SubStats);
        double? reforge = info.Level == 85
            ? EquipmentScoreCalculator.CalculateReforged(info.SubStats)
            : null;
        var lines = new List<string>
        {
            $"{info.Quality}  {info.Level}级  +{info.EnhanceLevel}".Trim(),
            info.SetName,
            $"主属性 {info.MainStatName} {info.MainStatValue}".Trim(),
        };
        foreach (var sub in info.SubStats)
        {
            var converted = sub.IsConverted ? " 已转换" : string.Empty;
            lines.Add($"{sub.Name} {sub.Value}{converted}".Trim());
        }
        lines.Add(ScoreLine(actual, reforge));
        if (!string.IsNullOrWhiteSpace(action))
            lines.Add(action);
        return string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrWhiteSpace(line)));
    }

    public static int? NextEnhance(int enhanceLevel) => enhanceLevel switch
    {
        < 3 => 3,
        < 6 => 6,
        < 9 => 9,
        < 12 => 12,
        < 15 => 15,
        _ => null,
    };
}

/// <summary>悬浮窗吸附：靠屏幕边缘，或贴住模拟器窗口的外侧。</summary>
public static class OverlayPlacement
{
    public static Point Snap(Rectangle bounds, Rectangle workArea, Rectangle? emulator, int distance = 18)
    {
        var x = SnapEdge(bounds.X, bounds.Width, workArea.Left, workArea.Right, distance);
        var y = SnapEdge(bounds.Y, bounds.Height, workArea.Top, workArea.Bottom, distance);
        if (emulator is Rectangle host && host.Width > 0 && host.Height > 0)
        {
            x = SnapBeside(x, bounds.Width, y, bounds.Height, host.Left, host.Right, host.Top, host.Bottom, distance);
            y = SnapBeside(y, bounds.Height, x, bounds.Width, host.Top, host.Bottom, host.Left, host.Right, distance);
        }

        return ClampVisible(x, y, bounds.Width, bounds.Height, workArea);
    }

    public static Point PlaceBeside(Rectangle emulator, Size overlay, Rectangle workArea)
    {
        var y = Math.Clamp(emulator.Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - overlay.Height));
        var right = emulator.Right + 8;
        if (right + overlay.Width <= workArea.Right)
            return new Point(right, y);
        var left = emulator.Left - overlay.Width - 8;
        if (left >= workArea.Left)
            return new Point(left, y);
        return new Point(
            Math.Max(workArea.Left, workArea.Right - overlay.Width - 12),
            Math.Max(workArea.Top, workArea.Bottom - overlay.Height - 12));
    }

    private static int SnapEdge(int origin, int size, int areaStart, int areaEnd, int distance)
    {
        if (Math.Abs(origin - areaStart) <= distance)
            return areaStart;
        if (Math.Abs(origin + size - areaEnd) <= distance)
            return areaEnd - size;
        return origin;
    }

    /// <summary>沿一条轴贴住宿主窗口。other* 是另一条轴，用来确认悬浮窗确实挨着宿主。</summary>
    private static int SnapBeside(
        int origin, int size, int otherOrigin, int otherSize,
        int hostStart, int hostEnd, int otherHostStart, int otherHostEnd, int distance)
    {
        var otherEnd = otherOrigin + otherSize;
        if (otherOrigin >= otherHostEnd || otherEnd <= otherHostStart)
            return origin;

        var end = origin + size;
        if (Math.Abs(end - hostStart) <= distance)
            return hostStart - size;
        if (Math.Abs(origin - hostEnd) <= distance)
            return hostEnd;
        return origin;
    }

    private static Point ClampVisible(int x, int y, int width, int height, Rectangle workArea)
    {
        const int visible = 48;
        var minX = workArea.Left - Math.Max(0, width - visible);
        var maxX = workArea.Right - visible;
        var minY = workArea.Top;
        var maxY = workArea.Bottom - Math.Min(height, visible);
        return new Point(Math.Clamp(x, minX, Math.Max(minX, maxX)), Math.Clamp(y, minY, Math.Max(minY, maxY)));
    }
}

/// <summary>一个可见的模拟器主窗口。</summary>
public readonly record struct EmulatorWindowCandidate(string Title, Rectangle Bounds);

/// <summary>
/// 多开时优先贴当前 ADB 设备对应的窗口。
/// 端口写在标题里最优先；否则按 MuMu（16384 起、每台 +32）、雷电（5555 起、每台 +2）
/// 和 BlueStacks（5555 起、每台 +10）反推序号，匹配标题末尾的“-序号”。
/// 对不上时仍用面积最大的窗口。
/// </summary>
public static class EmulatorWindowSelector
{
    private static readonly Regex TitleIndexPattern = new(@"(?:[-－—_（(])\s*(\d{1,2})\s*[）)]?\s*$", RegexOptions.CultureInvariant);

    public static Rectangle? Choose(IReadOnlyList<EmulatorWindowCandidate> windows, string? adbSerial)
    {
        if (windows.Count == 0)
            return null;
        if (windows.Count == 1 || string.IsNullOrWhiteSpace(adbSerial))
            return Largest(windows);

        var port = TryPort(adbSerial);
        var indexes = port is int value ? CandidateIndexes(value).ToHashSet() : [];
        var bestScore = 0;
        EmulatorWindowCandidate? best = null;
        var bestArea = 0L;
        foreach (var window in windows)
        {
            var score = Score(window.Title, port, indexes);
            var area = (long)window.Bounds.Width * window.Bounds.Height;
            if (score > bestScore || score == bestScore && score > 0 && area > bestArea)
            {
                bestScore = score;
                best = window;
                bestArea = area;
            }
        }

        return bestScore > 0 && best is EmulatorWindowCandidate chosen
            ? chosen.Bounds
            : Largest(windows);
    }

    private static Rectangle Largest(IReadOnlyList<EmulatorWindowCandidate> windows)
        => windows.OrderByDescending(window => (long)window.Bounds.Width * window.Bounds.Height).First().Bounds;

    private static int Score(string title, int? port, HashSet<int> indexes)
    {
        if (port is int value && ContainsToken(title, value.ToString()))
            return 100;
        var titleIndex = TitleIndex(title);
        if (titleIndex is int index && indexes.Contains(index))
            return 60;
        if (titleIndex == null && indexes.Contains(0))
            return 15;
        return 0;
    }

    private static bool ContainsToken(string title, string token)
    {
        var start = 0;
        while ((start = title.IndexOf(token, start, StringComparison.Ordinal)) >= 0)
        {
            var before = start == 0 || !char.IsDigit(title[start - 1]);
            var after = start + token.Length >= title.Length || !char.IsDigit(title[start + token.Length]);
            if (before && after)
                return true;
            start += token.Length;
        }
        return false;
    }

    private static int? TitleIndex(string title)
    {
        var match = TitleIndexPattern.Match(title);
        return match.Success && int.TryParse(match.Groups[1].Value, out var index) ? index : null;
    }

    private static int? TryPort(string serial)
    {
        var colon = serial.LastIndexOf(':');
        var token = colon >= 0 ? serial[(colon + 1)..] : serial;
        return int.TryParse(token, out var port) ? port : null;
    }

    private static IEnumerable<int> CandidateIndexes(int port)
    {
        if (port >= 16384 && (port - 16384) % 32 == 0)
        {
            var index = (port - 16384) / 32;
            if (index is >= 0 and <= 32)
                yield return index;
        }
        if (port is >= 5555 and <= 5605 && (port - 5555) % 2 == 0)
        {
            var index = (port - 5555) / 2;
            if (index is >= 0 and <= 16)
                yield return index;
        }
        if (port is >= 5555 and <= 5715 && (port - 5555) % 10 == 0)
        {
            var index = (port - 5555) / 10;
            if (index is >= 0 and <= 16)
                yield return index;
        }
    }
}
