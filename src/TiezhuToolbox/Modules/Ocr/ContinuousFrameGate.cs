using System.Security.Cryptography;
using OpenCvSharp;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>
/// 持续识别的画面去重。只比较装备面板和标题条的像素；右侧材料和角色动画不参与。
/// 像素有任一变化就重新识别。感知哈希相同不能当成装备没变。
/// 连续跳过满 5 秒后强制再跑一次完整识别。校验没通过的结果不进入跳过。
/// </summary>
public sealed class ContinuousFrameGate
{
    public static readonly TimeSpan ForceFullRecognitionInterval = TimeSpan.FromSeconds(5);

    private byte[]? _fingerprint;
    private int _width;
    private int _height;
    private string? _deviceSerial;
    private EquipmentInfo? _info;
    private bool _validated;
    private DateTime _lastFullUtc;
    private Rect _panelRect;

    public int ConsecutiveSkips { get; private set; }

    /// <summary>上一帧完整识别时的装备面板。只有指纹仍然一致时，这个位置才有效。</summary>
    public Rect? LastPanelRect => _validated ? _panelRect : null;

    public void Invalidate()
    {
        _fingerprint = null;
        _info = null;
        _validated = false;
        _deviceSerial = null;
        ConsecutiveSkips = 0;
    }

    /// <summary>
    /// 设备、分辨率和关键区域像素都没变，且距上次完整识别不足 5 秒时，返回上次已校验的结果。
    /// 返回的是副本，调用方改动不会写回缓存。
    /// </summary>
    public bool TryReuse(Mat frame, string deviceSerial, DateTime utcNow, out EquipmentInfo? info)
    {
        info = null;
        if (!_validated || _info == null || _fingerprint == null)
            return false;
        if (!string.Equals(deviceSerial, _deviceSerial, StringComparison.Ordinal))
            return false;
        if (frame.Width != _width || frame.Height != _height)
            return false;
        if (utcNow - _lastFullUtc >= ForceFullRecognitionInterval)
            return false;

        var fingerprint = Fingerprint(frame, out var panel);
        if (fingerprint == null || !fingerprint.AsSpan().SequenceEqual(_fingerprint))
            return false;
        if (panel != _panelRect)
            return false;

        info = Clone(_info);
        ConsecutiveSkips++;
        return true;
    }

    /// <summary>记下一次完整识别。校验未通过时不记录，下一帧会重新检测。</summary>
    public void Remember(Mat frame, string deviceSerial, EquipmentInfo info, bool validated, DateTime utcNow)
    {
        if (!validated)
        {
            Invalidate();
            return;
        }

        var fingerprint = Fingerprint(frame, out var panel);
        Commit(fingerprint, panel, frame.Width, frame.Height, deviceSerial, info, true, utcNow);
    }

    /// <summary>
    /// 用进入转换页之前的画面登记结果。下一轮持续识别看到的仍是背包，
    /// 不能拿转换页的像素去比较。
    /// </summary>
    public void Commit(
        byte[]? fingerprint,
        Rect panel,
        int width,
        int height,
        string deviceSerial,
        EquipmentInfo info,
        bool validated,
        DateTime utcNow)
    {
        if (!validated || fingerprint == null)
        {
            Invalidate();
            return;
        }

        _fingerprint = fingerprint;
        _panelRect = panel;
        _width = width;
        _height = height;
        _deviceSerial = deviceSerial;
        _info = Clone(info);
        _validated = true;
        _lastFullUtc = utcNow;
        ConsecutiveSkips = 0;
    }

    /// <summary>装备面板加上左上角标题条的像素摘要。区域对不上或空图时返回 null。</summary>
    public static byte[]? Fingerprint(Mat frame)
        => Fingerprint(frame, out _);

    private static byte[]? Fingerprint(Mat frame, out Rect panel)
    {
        panel = default;
        if (frame.Empty() || frame.Width < 32 || frame.Height < 32)
            return null;

        panel = ImagePreprocessor.GetEquipmentPanelRect(frame);
        var titleWidth = Math.Max(1, frame.Width * 35 / 100);
        var titleHeight = Math.Max(1, frame.Height * 9 / 100);
        var title = new Rect(0, 0, Math.Min(frame.Width, titleWidth), Math.Min(frame.Height, titleHeight));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(frame.Width));
        hash.AppendData(BitConverter.GetBytes(frame.Height));
        if (!AppendRegion(hash, frame, panel) || !AppendRegion(hash, frame, title))
            return null;
        return hash.GetHashAndReset();
    }

    private static bool AppendRegion(IncrementalHash hash, Mat source, Rect rect)
    {
        using var view = ImagePreprocessor.Crop(source, rect);
        if (view.Empty())
            return false;

        var width = view.Width;
        var height = view.Height;
        var channels = view.Channels();
        var step = (int)view.Step();
        var rowBytes = width * channels;
        if (rowBytes <= 0 || step < rowBytes)
            return false;

        hash.AppendData(BitConverter.GetBytes(rect.X));
        hash.AppendData(BitConverter.GetBytes(rect.Y));
        hash.AppendData(BitConverter.GetBytes(width));
        hash.AppendData(BitConverter.GetBytes(height));
        var buffer = new byte[rowBytes];
        unsafe
        {
            var data = (byte*)view.Data;
            for (var y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy((IntPtr)(data + y * step), buffer, 0, rowBytes);
                hash.AppendData(buffer);
            }
        }

        return true;
    }

    private static EquipmentInfo Clone(EquipmentInfo info) => new()
    {
        Level = info.Level,
        EnhanceLevel = info.EnhanceLevel,
        Quality = info.Quality,
        MainStatName = info.MainStatName,
        MainStatValue = info.MainStatValue,
        SetName = info.SetName,
        Score = info.Score,
        RawText = info.RawText,
        SubStats = info.SubStats.Select(sub => new SubStat
        {
            Name = sub.Name,
            Value = sub.Value,
            EnhanceValue = sub.EnhanceValue,
            RollCount = sub.RollCount,
            IsConverted = sub.IsConverted,
        }).ToList(),
    };
}
