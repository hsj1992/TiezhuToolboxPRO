using System.Text.Json;
using TiezhuToolbox.Modules.Ocr;

namespace OcrTest;

internal sealed record OcrInput(string TemplateDirectory, string[] Images)
{
    internal static string RepositoryPath(params string[] parts)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "TiezhuToolbox", "TiezhuToolbox.csproj")))
                return Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
        }
        return Path.GetFullPath(Path.Combine(parts));
    }

    public static OcrInput Parse(string[] args)
    {
        string? screenshots = null;
        var templates = Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");
        var images = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option is "--screenshots" or "--templates")
            {
                if (++index >= args.Length || args[index].StartsWith("--"))
                    throw new ArgumentException(option + " 后必须提供目录");
                if (option == "--screenshots") screenshots = Path.GetFullPath(args[index]);
                else templates = Path.GetFullPath(args[index]);
            }
            else if (option.StartsWith("--"))
                throw new ArgumentException("未知参数：" + option);
            else images.Add(option);
        }
        if (images.Count > 0)
            images = images.Select(path => Path.GetFullPath(path, screenshots ?? Environment.CurrentDirectory)).ToList();
        else if (screenshots != null)
            images = Directory.GetFiles(screenshots, "*.png").Where(path =>
                !Path.GetFileNameWithoutExtension(path).EndsWith("_debug") &&
                !Path.GetFileNameWithoutExtension(path).EndsWith("_level")).Order().ToList();
        else
        {
            images = [Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "converted.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "converted-hidden-roll.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "before-reforge.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "unconverted.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels", "level-80.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels", "level-90-red-badge.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels", "level-90-locked.png"),
                      Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrStats", "speed-value-detached.png")];
            foreach (var image in images)
                if (!File.Exists(Path.ChangeExtension(image, ".expected.json")))
                    throw new FileNotFoundException("缺少固定样本预期：" + Path.ChangeExtension(image, ".expected.json"));
        }
        if (images.Count == 0)
            throw new ArgumentException("没有找到 OCR 样本");
        foreach (var path in images)
            if (!File.Exists(path)) throw new FileNotFoundException("截图不存在：" + path, path);
        if (!Directory.Exists(templates))
            throw new DirectoryNotFoundException("模板目录不存在：" + templates);
        return new OcrInput(templates, images.ToArray());
    }

    public static void Validate(string imagePath, EquipmentInfo actual)
    {
        if (actual.RawText.Contains("[OCR 失败:", StringComparison.Ordinal) || actual.Level <= 0
            || actual.SubStats.Count == 0 || !double.IsFinite(actual.Score) || actual.Score <= 0)
            throw new InvalidDataException("OCR 未识别出完整装备：" + imagePath + "\n" + actual.RawText);
        var expectedPath = Path.ChangeExtension(imagePath, ".expected.json");
        if (!File.Exists(expectedPath))
        {
            Console.WriteLine("诊断样本：未提供预期文件，仅校验基本识别结果。");
            return;
        }
        var expected = JsonSerializer.Deserialize<EquipmentInfo>(File.ReadAllText(expectedPath))
            ?? throw new InvalidDataException("预期文件为空：" + expectedPath);
        if (!expected.HasSameContent(actual))
            throw new InvalidDataException("OCR 结果与固定预期不符：" + expectedPath + "\n实际：" + JsonSerializer.Serialize(actual));
        Console.WriteLine("固定预期校验通过：" + Path.GetFileName(expectedPath));
    }
}
