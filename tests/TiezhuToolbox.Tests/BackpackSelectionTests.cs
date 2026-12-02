using OpenCvSharp;
using TiezhuToolbox.Modules.Automation;
using Xunit;

namespace TiezhuToolbox.Tests;

public sealed class BackpackSelectionTests
{
    [Theory]
    [InlineData("backpack-locked.png", 0, 1.0)]
    [InlineData("backpack-unlocked-ring.png", 1, 1.0)]
    [InlineData("backpack-unlocked.png", 1, 0.75)]
    [InlineData("backpack-unlocked.png", 1, 1.5)]
    public void Finds_the_highlighted_equipment_in_backpack_screenshots(string file, int index, double scale)
    {
        using var original = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
        Assert.False(original.Empty());
        using var screenshot = new Mat();
        Cv2.Resize(original, screenshot, new OpenCvSharp.Size((int)(original.Width * scale), (int)(original.Height * scale)),
            interpolation: scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        var selection = Assert.IsType<BackpackSelection>(BackpackSelectionDetector.Find(screenshot));
        Assert.Equal(index, selection.Index);
        Assert.Equal(new System.Drawing.Point((int)Math.Round((188 + (index + 1) * 172) * scale),
            (int)Math.Round(194 * scale)), selection.NextCenter);
    }

    [Fact]
    public void Advances_to_the_next_row_and_rejects_ambiguous_or_missing_outlines()
    {
        using var screenshot = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        Assert.Null(BackpackSelectionDetector.Find(screenshot));
        var gold = new Scalar(140, 225, 255);
        Cv2.Rectangle(screenshot, new Rect(658, 148, 172, 121), gold, 3);
        var selection = Assert.IsType<BackpackSelection>(BackpackSelectionDetector.Find(screenshot));
        Assert.Equal(3, selection.Index);
        Assert.Equal(new System.Drawing.Point(188, 322), selection.NextCenter);
        Cv2.Rectangle(screenshot, new Rect(142, 276, 172, 121), gold, 3);
        Assert.Null(BackpackSelectionDetector.Find(screenshot));
    }
}
