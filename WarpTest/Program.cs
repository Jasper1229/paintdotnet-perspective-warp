using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using PerspectiveWarp;

/// <summary>
/// Checks the warp math without Paint.NET. Pass a file name to also save a preview picture.
/// The exit code is the number of failed checks.
/// </summary>
internal static class Program
{
    private const int Width = 400;
    private const int Height = 300;

    /// <summary>An uneven four-sided shape, like a sign seen at an angle.</summary>
    private static readonly Pt[] SlantedQuad = { new Pt(120, 60), new Pt(520, 140), new Pt(480, 330), new Pt(60, 390) };

    private static int failures;

    private static int Main(string[] args)
    {
        UnmovedImageIsUnchanged();
        WholePixelMoveIsExact();
        CornersLandOnCorners();
        CentreFollowsTruePerspective();
        ShrinkingDoesNotAlias();
        SlantedQuadFlattensBack();
        UnmovedQuadSelectionIsUnchanged();
        InvalidShapesAreRejected();
        MeasureSpeed();

        if (args.Length > 0)
            SavePreview(args[0]);

        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures;
    }

    // ---- Tests ----

    private static void UnmovedImageIsUnchanged()
    {
        TestImage source = TestImage.Noise(Width, Height);
        Pt[] samePlace = Rect(0, 0, Width, Height);

        foreach (bool fast in new[] { false, true })
        {
            TestImage result = Warp(source, samePlace, new TestImage(Width, Height), fast);
            int difference = LargestDifference(source, result);
            Check($"unmoved image is unchanged (fast={fast})", difference == 0, $"max difference {difference}");
        }
    }

    private static void WholePixelMoveIsExact()
    {
        const int moveX = 37, moveY = 21;
        TestImage source = TestImage.Noise(Width, Height);
        TestImage result = Warp(source, Rect(moveX, moveY, Width, Height), new TestImage(600, 400));

        int difference = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                for (int channel = 0; channel < 4; channel++)
                    difference = Math.Max(difference, Math.Abs(result[x + moveX, y + moveY, channel] - source[x, y, channel]));

        Check("whole-pixel move is exact", difference == 0, $"max difference {difference}");
    }

    private static void CornersLandOnCorners()
    {
        TestImage result = Warp(TestImage.Gradient(Width, Height), SlantedQuad, new TestImage(640, 440));
        Pt centre = Average(SlantedQuad);
        Pt[] expected = { new Pt(0, 0), new Pt(1, 0), new Pt(1, 1), new Pt(0, 1) };

        for (int i = 0; i < 4; i++)
        {
            // Look just inside the corner, to stay clear of the smoothed edge.
            Pt inside = Lerp(SlantedQuad[i], centre, 0.02);
            int x = (int)inside.X, y = (int)inside.Y;
            double errorX = Math.Abs(result[x, y, TestImage.Blue] / 255.0 - expected[i].X);
            double errorY = Math.Abs(result[x, y, TestImage.Green] / 255.0 - expected[i].Y);
            bool opaque = result[x, y, TestImage.Alpha] == 255;
            Check($"corner {i} lands on its corner", errorX < 0.05 && errorY < 0.05 && opaque, $"off by {errorX:f2}, {errorY:f2}");
        }

        Check("outside the shape is untouched", result[0, 0, TestImage.Alpha] == 0);
    }

    /// <summary>In real perspective, the source's centre lands where the diagonals cross. A plain stretch gets this wrong.</summary>
    private static void CentreFollowsTruePerspective()
    {
        TestImage result = Warp(TestImage.Gradient(Width, Height), SlantedQuad, new TestImage(640, 440));

        Pt diagonal1 = SlantedQuad[2] - SlantedQuad[0];
        Pt diagonal2 = SlantedQuad[3] - SlantedQuad[1];
        double t = Pt.Cross(SlantedQuad[1] - SlantedQuad[0], diagonal2) / Pt.Cross(diagonal1, diagonal2);
        Pt crossing = Lerp(SlantedQuad[0], SlantedQuad[2], t);

        int blue = result[(int)crossing.X, (int)crossing.Y, TestImage.Blue];
        int green = result[(int)crossing.X, (int)crossing.Y, TestImage.Green];
        Check("centre follows true perspective", Math.Abs(blue - 127) < 3 && Math.Abs(green - 127) < 3, $"{blue}, {green} (expected 127)");
    }

    private static void ShrinkingDoesNotAlias()
    {
        TestImage result = Warp(TestImage.Checkerboard(1024), Rect(10, 10, 77, 53), new TestImage(100, 80));

        // Far-away black and white squares should blend to an even gray, with no patterns.
        int darkest = 255, lightest = 0;
        for (int y = 12; y < 60; y++)
        {
            for (int x = 12; x < 85; x++)
            {
                darkest = Math.Min(darkest, result[x, y, TestImage.Blue]);
                lightest = Math.Max(lightest, result[x, y, TestImage.Blue]);
            }
        }
        Check("shrinking does not alias", darkest > 115 && lightest < 140, $"gray range {darkest}..{lightest}");
    }

    private static void SlantedQuadFlattensBack()
    {
        TestImage original = TestImage.Gradient(Width, Height);
        TestImage slanted = Warp(original, SlantedQuad, new TestImage(640, 440));
        var flatten = new QuadMap(Rect(0, 0, Width, Height), SlantedQuad);
        TestImage flattened = Render(slanted, flatten, new TestImage(Width, Height));

        const int margin = 6;   // skip the smoothed edges
        int difference = 0;
        for (int y = margin; y < Height - margin; y++)
            for (int x = margin; x < Width - margin; x++)
                foreach (int channel in new[] { TestImage.Blue, TestImage.Green })
                    difference = Math.Max(difference, Math.Abs(flattened[x, y, channel] - original[x, y, channel]));

        Check("slanted shape flattens back to the original", difference <= 3, $"max difference {difference}");
    }

    private static void UnmovedQuadSelectionIsUnchanged()
    {
        Pt[] selection = { new Pt(50, 40), new Pt(350, 80), new Pt(330, 260), new Pt(30, 280) };
        TestImage source = TestImage.Noise(Width, Height);
        TestImage result = Render(source, new QuadMap(selection, selection), source.Clone());

        int difference = LargestDifference(source, result);
        Check("unmoved quad selection is unchanged", difference <= 1, $"max difference {difference}");
    }

    private static void InvalidShapesAreRejected()
    {
        Pt[] q = SlantedQuad;
        Pt[] folded = { q[0], q[2], q[1], q[3] };
        Pt[] concave = { new Pt(0, 0), new Pt(100, 0), new Pt(20, 20), new Pt(0, 100) };
        Pt[] mirrored = { q[1], q[0], q[3], q[2] };

        Check("folded shape is rejected", !QuadMap.IsValid(folded));
        Check("concave shape is rejected", !QuadMap.IsValid(concave));
        Check("mirrored shape is accepted", QuadMap.IsValid(mirrored));
    }

    // ---- Extras ----

    private static void MeasureSpeed()
    {
        TestImage source = TestImage.Noise(3840, 2160);
        var map = new QuadMap(new[] { new Pt(500, 200), new Pt(3500, 500), new Pt(3300, 1900), new Pt(300, 2100) }, source.Width, source.Height);

        var clock = Stopwatch.StartNew();
        var warper = new Warper(source.Pixels, null, source.Width, source.Height);
        long prepare = clock.ElapsedMilliseconds;

        clock.Restart();
        Render(warper, map, new TestImage(source.Width, source.Height), fast: true);
        long dragging = clock.ElapsedMilliseconds;

        clock.Restart();
        Render(warper, map, new TestImage(source.Width, source.Height), fast: false);
        long final = clock.ElapsedMilliseconds;

        Console.WriteLine($"4K timing: prepare {prepare} ms, while dragging {dragging} ms, final {final} ms");
    }

    private static void SavePreview(string path)
    {
        Pt[] billboard = { new Pt(150, 60), new Pt(780, 170), new Pt(760, 400), new Pt(130, 500) };
        TestImage background = TestImage.SolidColor(900, 560, Color.FromArgb(110, 140, 170));
        Warp(TestImage.SaleSign(800, 500), billboard, background).Save(path);
    }

    // ---- Helpers ----

    /// <summary>Warps the whole source image onto the given corners, drawing over <paramref name="target"/>.</summary>
    private static TestImage Warp(TestImage source, Pt[] corners, TestImage target, bool fast = false) =>
        Render(source, new QuadMap(corners, source.Width, source.Height), target, fast);

    private static TestImage Render(TestImage source, QuadMap map, TestImage target, bool fast = false) =>
        Render(new Warper(source.Pixels, null, source.Width, source.Height), map, target, fast);

    private static unsafe TestImage Render(Warper warper, QuadMap map, TestImage target, bool fast)
    {
        Parallel.For(0, target.Height, y =>
        {
            fixed (byte* pixels = target.Pixels)
            {
                byte* row = pixels + (long)y * target.Width * 4;
                warper.RenderRow(map, row, 0, y, target.Width, fast);
            }
        });
        return target;
    }

    private static Pt[] Rect(double x, double y, double width, double height) =>
        new[] { new Pt(x, y), new Pt(x + width, y), new Pt(x + width, y + height), new Pt(x, y + height) };

    private static Pt Lerp(Pt from, Pt to, double t) =>
        new Pt(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);

    private static Pt Average(Pt[] points)
    {
        var sum = new Pt(0, 0);
        foreach (Pt point in points)
            sum += point;
        return new Pt(sum.X / points.Length, sum.Y / points.Length);
    }

    private static int LargestDifference(TestImage a, TestImage b)
    {
        int largest = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
            largest = Math.Max(largest, Math.Abs(a.Pixels[i] - b.Pixels[i]));
        return largest;
    }

    private static void Check(string name, bool passed, string detail = "")
    {
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {name}  {detail}".TrimEnd());
        if (!passed)
            failures++;
    }
}
