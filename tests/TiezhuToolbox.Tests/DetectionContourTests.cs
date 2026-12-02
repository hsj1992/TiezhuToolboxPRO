using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;
using Xunit;
using Point = OpenCvSharp.Point;

namespace TiezhuToolbox.Tests;

public class DetectionContourTests
{
    [Fact]
    public void Local_mask_matches_full_mask_at_edges_and_for_concave_thin_and_single_point_shapes()
    {
        using var map = new Mat(41, 53, MatType.CV_32FC1);
        var height = map.Height;
        var width = map.Width;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            map.Set(y, x, ((x * 7 + y * 13) % 101) / 100f);
        Point[][] contours = [
            [new(0, 0), new(52, 0), new(52, 40), new(0, 40)],
            [new(0, 0), new(12, 0), new(12, 3), new(3, 3), new(3, 12), new(0, 12)],
            [new(42, 30), new(52, 30), new(52, 40), new(42, 40)],
            [new(4, 7), new(29, 7)], [new(52, 40)],
            [new(10, 10), new(10, 10), new(16, 11), new(13, 18)],
        ];
        foreach (var contour in contours) AssertEquivalent(map, contour);
    }

    [Fact]
    public void Non_contiguous_probability_roi_and_random_polygons_preserve_threshold_decisions()
    {
        using var parent = new Mat(84, 130, MatType.CV_32FC1);
        var random = new Random(20260930);
        var height = parent.Height;
        var width = parent.Width;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++) parent.Set(y, x, (float)random.NextDouble());
        using var map = new Mat(parent, new Rect(11, 7, 96, 60));
        Assert.False(map.IsContinuous());
        for (var i = 0; i < 100; i++)
        {
            var contour = Enumerable.Range(0, 8).Select(_ => new Point(random.Next(96), random.Next(60))).ToArray();
            AssertEquivalent(map, contour);
        }
        foreach (var value in new[] { .49999997f, .5f, .50000006f })
        {
            map.SetTo(new Scalar(value));
            AssertEquivalent(map, [new(1, 1), new(91, 3), new(45, 58)]);
        }
    }

    private static void AssertEquivalent(Mat map, Point[] contour)
    {
        using var mask = new Mat(map.Rows, map.Cols, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1);
        var expected = Cv2.Mean(map, mask).Val0;
        var actual = DetectionContourScorer.Mean(map, contour, Cv2.BoundingRect(contour));
        Assert.Equal(expected, actual, 12);
        Assert.Equal((float)expected >= .5f, (float)actual >= .5f);
    }

    [Fact]
    public void Inference_options_reject_invalid_thread_counts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PaddleOcrOptions(-1, 2).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PaddleOcrOptions(2, 65).Validate());
        new PaddleOcrOptions().Validate();
    }
}
