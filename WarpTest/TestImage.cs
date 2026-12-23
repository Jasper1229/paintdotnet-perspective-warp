using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

/// <summary>A plain BGRA image, plus the sample pictures the tests use.</summary>
internal sealed class TestImage
{
    public const int Blue = 0, Green = 1, Red = 2, Alpha = 3;

    public readonly int Width;
    public readonly int Height;
    public readonly byte[] Pixels;

    public TestImage(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
    }

    public byte this[int x, int y, int channel]
    {
        get => Pixels[(y * Width + x) * 4 + channel];
        set => Pixels[(y * Width + x) * 4 + channel] = value;
    }

    public TestImage Clone()
    {
        var copy = new TestImage(Width, Height);
        Pixels.CopyTo(copy.Pixels, 0);
        return copy;
    }

    /// <summary>Opaque random noise: any resampling at all will change it.</summary>
    public static TestImage Noise(int width, int height)
    {
        var image = new TestImage(width, height);
        new Random(1).NextBytes(image.Pixels);
        for (int i = Alpha; i < image.Pixels.Length; i += 4)
            image.Pixels[i] = 255;
        return image;
    }

    /// <summary>Blue rises left to right and green top to bottom, so a color tells you where it came from.</summary>
    public static TestImage Gradient(int width, int height)
    {
        var image = new TestImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y, Blue] = (byte)(x * 255 / (width - 1));
                image[x, y, Green] = (byte)(y * 255 / (height - 1));
                image[x, y, Alpha] = 255;
            }
        }
        return image;
    }

    /// <summary>One-pixel black and white squares, the worst case for shrinking.</summary>
    public static TestImage Checkerboard(int size)
    {
        var image = new TestImage(size, size);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                byte value = (x + y) % 2 == 0 ? (byte)0 : (byte)255;
                image[x, y, Blue] = image[x, y, Green] = image[x, y, Red] = value;
                image[x, y, Alpha] = 255;
            }
        }
        return image;
    }

    public static TestImage SolidColor(int width, int height, Color color)
    {
        var image = new TestImage(width, height);
        for (int i = 0; i < image.Pixels.Length; i += 4)
        {
            image.Pixels[i + Blue] = color.B;
            image.Pixels[i + Green] = color.G;
            image.Pixels[i + Red] = color.R;
            image.Pixels[i + Alpha] = 255;
        }
        return image;
    }

    /// <summary>A sign with a grid and text, for judging the warp by eye.</summary>
    public static TestImage SaleSign(int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Arial", 110, FontStyle.Bold))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Crimson);
            graphics.DrawString("SALE 50%", font, Brushes.White, 20, 150);
            for (int x = 0; x <= width; x += 50)
                graphics.DrawLine(Pens.Gold, x, 0, x, height);
            for (int y = 0; y <= height; y += 50)
                graphics.DrawLine(Pens.Gold, 0, y, width, y);
        }

        var image = new TestImage(width, height);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(data.Scan0, image.Pixels, 0, image.Pixels.Length);
        bitmap.UnlockBits(data);
        return image;
    }

    public void Save(string path)
    {
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(Pixels, 0, data.Scan0, Pixels.Length);
        bitmap.UnlockBits(data);
        bitmap.Save(path);
    }
}
