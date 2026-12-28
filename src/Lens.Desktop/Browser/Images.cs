using System.Buffers.Binary;
using System.Windows.Media.Imaging;

namespace Lens.Desktop.Browser;

internal static class Images
{
    public static BitmapSource Bitmap(byte[] data, int width = 0)
    {
        if (data.Length is < 24 or > 25_000_000 ||
            !data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("올바른 PNG 이미지가 아닙니다.");
        var w = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16));
        var h = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
        if (w is 0 or > 8192 || h is 0 or > 8192 || (long)w * h > 16_000_000)
            throw new InvalidDataException("작은 영역을 선택하세요.");
        using var input = new MemoryStream(data);
        BitmapImage bitmap = new();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = input;
        if (width > 0 && width < w)
            bitmap.DecodePixelWidth = width;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
    public static byte[] Png(BitmapSource image)
    {
        using var stream = new MemoryStream();
        PngBitmapEncoder enc = new();
        enc.Frames.Add(BitmapFrame.Create(image));
        enc.Save(stream);
        return stream.ToArray();
    }
    public static Snapshot Make(Reading reading, byte[] bytes)
    {
        if (!reading.Valid())
            throw new LensException("선택 범위를 확인하세요.");
        var full = Bitmap(bytes);
        var ratio = Math.Min(1, Math.Min(340.0 / full.PixelWidth, 200.0 / full.PixelHeight));
        BitmapSource thumb = ratio < 1 ? new TransformedBitmap(full, new ScaleTransform(ratio, ratio)) : full;
        var preview = Png(thumb);
        const int w = 48, h = 32;
        var small = new TransformedBitmap(thumb, new ScaleTransform((double)w / thumb.PixelWidth, (double)h / thumb.PixelHeight));
        var rgb = new FormatConvertedBitmap(small, PixelFormats.Rgb24, null, 0);
        var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
        rgb.CopyPixels(pixels, rgb.PixelWidth * 3, 0);
        return new Snapshot(reading, bytes, pixels, preview, DateTimeOffset.UtcNow)
        {
            ImageHash = Snapshot.ComputeHash(bytes)
        };
    }
}
