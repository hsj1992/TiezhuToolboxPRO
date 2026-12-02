using OpenCvSharp;
using TiezhuToolbox.Modules.Automation;
using Xunit;

namespace TiezhuToolbox.Tests;

public sealed class AutomationPerceptionTests
{
    [Fact]
    public void Cached_screen_evidence_is_replaced_on_a_new_frame_and_rejects_disposed_frames()
    {
        using var perception = new AutomationPerception(Path.Combine(AppContext.BaseDirectory, "Assets", "Templates"), false);
        using var reference = new AutomationScreenMatcher();
        var realPng = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "backpack-locked.png"));
        using var backpack = ScreenshotFrame.Create("offline-match", realPng);
        using var empty = new Mat(backpack.Height, backpack.Width, MatType.CV_8UC3, Scalar.Black);
        Cv2.ImEncode(".png", empty, out var emptyPng);
        using var blankFrame = ScreenshotFrame.Create("offline-match", emptyPng);

        var expectedButton = reference.Find(backpack.Mat, AutomationTemplate.BackpackEnhance);
        var expectedScreen = reference.DetectScreen(backpack.Mat, out var expectedConfidence);
        Assert.Equal(AutomationGameScreen.Backpack, expectedScreen);
        Assert.Equal(expectedScreen, perception.DetectScreen(backpack, out var firstConfidence));
        Assert.Equal(expectedConfidence, firstConfidence);
        Assert.Equal(expectedButton, perception.Find(backpack, AutomationTemplate.BackpackEnhance));
        Assert.Equal(reference.HasRegisteredMaterials(backpack.Mat), perception.HasRegisteredMaterials(backpack));

        Assert.Equal(AutomationGameScreen.Unknown, perception.DetectScreen(blankFrame, out _));
        var blankButton = perception.Find(blankFrame, AutomationTemplate.BackpackEnhance);
        Assert.NotEqual(expectedButton, blankButton);
        Assert.Equal(reference.Find(blankFrame.Mat, AutomationTemplate.BackpackEnhance), blankButton);
        Assert.Equal(expectedButton, perception.Find(backpack, AutomationTemplate.BackpackEnhance));
        backpack.Dispose();
        Assert.Throws<ObjectDisposedException>(() => perception.DetectScreen(backpack, out _));
    }
}
