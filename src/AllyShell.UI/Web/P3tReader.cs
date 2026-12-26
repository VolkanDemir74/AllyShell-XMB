using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AllyShell.UI.Web;

// Read only visual assets. Never run a theme's scripts or use its paths on disk.
internal sealed class P3tReader(byte[] bytes, string directory, Func<string, string?> asset)
{
    private int _remaining = 128 * 1024 * 1024;
    private readonly List<string> _pictures = [];
    private readonly Dictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase);

    internal object Read(string key, string fallback)
    {
        string? name = null, author = null, thumb = null, notification = null;
        int? color = null;
        foreach (var row in Rows(bytes, "P3TF"))
        {
            switch (row.Tag)
            {
                case "info":
                    name = row.Text("name");
                    author = row.Text("author");
                    thumb = Gim(row.Data("icon"), "thumbnail");
                    break;
                case "icon":
                    var id = row.Text("id")?.ToLowerInvariant();
                    if (id != null && Regex.IsMatch(id, @"\Aicon_[a-z0-9_]{1,72}\z") && _icons.Count < 256 &&
                        Gim(row.Data("src"), id) is { } icon) _icons[id + ".png"] = icon;
                    break;
                case "notification":
                    notification = Gim(row.Data("src"), "notification");
                    break;
                case "color":
                    if (row.Fields.GetValueOrDefault("selection") is int c && c <= 12) color = c;
                    break;
                case "bgimage":
                    var jpeg = row.Data("hd");
                    if (jpeg.IsEmpty) jpeg = row.Data("sd");
                    if (jpeg.Span.StartsWith(new byte[] { 255, 216, 255 }) && _pictures.Count < 64)
                    {
                        var file = Path.Combine(directory, $"background-{_pictures.Count:D2}.jpg");
                        if (!File.Exists(file)) File.WriteAllBytes(file, jpeg.Span);
                        _pictures.Add(asset(file)!);
                    }
                    else if (row.Data("anim") is { Length: > 8 } raf && raf.Span.StartsWith("_RAF"u8))
                    {
                        try { ReadSlides(Inflate(raf[8..], 48 * 1024 * 1024)); }
                        catch (InvalidDataException) { /* Keep the static parts of an unsupported scene. */ }
                    }
                    break;
            }
        }
        if (_icons.Count == 0 && _pictures.Count == 0 && notification == null)
            throw new InvalidDataException("Desteklenen tema görseli bulunamadı.");
        return new { key, name = string.IsNullOrWhiteSpace(name) ? fallback : name, author,
            thumb = thumb ?? _pictures.FirstOrDefault(), icons = _icons, notification, color,
            background = _pictures.FirstOrDefault(), backgrounds = _pictures };
    }

    private sealed record Row(string Tag)
    {
        internal readonly Dictionary<string, object> Fields = new();
        internal string? Text(string key) => Fields.GetValueOrDefault(key) as string;
        internal ReadOnlyMemory<byte> Data(string key) => Fields.GetValueOrDefault(key) is ReadOnlyMemory<byte> m ? m : default;
    }

    private static int U32(ReadOnlySpan<byte> data, int offset) =>
        checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[offset..]));
    private static int U16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    // Both P3TF and decompressed RAFO use big-endian, table-relative offsets.
    private static IEnumerable<Row> Rows(byte[] source, string magic)
    {
        if (source.Length < 64 || Encoding.ASCII.GetString(source, 0, 4) != magic)
            throw new InvalidDataException("Geçersiz tema başlığı.");
        ReadOnlyMemory<byte> Table(int p) => source.AsMemory(U32(source, p), U32(source, p + 4));
        var nodes = Table(8);
        var ids = Table(16);
        var strings = Table(24);
        var blobs = Table(48);
        static string Text(ReadOnlyMemory<byte> table, int start)
        {
            var data = table.Span[start..];
            var end = data[..Math.Min(4096, data.Length)].IndexOf((byte)0);
            return end < 0 ? "" : Encoding.UTF8.GetString(data[..end]);
        }

        int count = 0;
        for (int p = 0; p < nodes.Length;)
        {
            if (++count > 4096) throw new InvalidDataException();
            var row = new Row(Text(strings, U32(nodes.Span, p)));
            int fields = U32(nodes.Span, p + 4);
            if (fields > 128 || nodes.Length - p < 28 + fields * 16) throw new InvalidDataException();
            p += 28;
            for (int i = 0; i < fields; ++i, p += 16)
            {
                var field = Text(strings, U32(nodes.Span, p));
                int type = U32(nodes.Span, p + 4);
                if (type == 1) row.Fields[field] = BinaryPrimitives.ReadInt32BigEndian(nodes.Span[(p + 8)..]);
                if (type == 3) row.Fields[field] = Text(strings, U32(nodes.Span, p + 8));
                if (type == 6) row.Fields[field] = blobs.Slice(U32(nodes.Span, p + 8), U32(nodes.Span, p + 12));
                if (type == 7 && field == "id") row.Fields[field] = Text(ids, checked(U32(nodes.Span, p + 8) + 4));
            }
            yield return row;
        }
    }

    private byte[] Inflate(ReadOnlyMemory<byte> data, int limit)
    {
        using var input = new MemoryStream(data.ToArray());
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        int n;
        while ((n = z.Read(buffer)) > 0)
        {
            if ((_remaining -= n) < 0 || output.Length + n > limit) throw new InvalidDataException();
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    private string? Gim(ReadOnlyMemory<byte> compressed, string id)
    {
        if (compressed.IsEmpty || compressed.Length > 4 * 1024 * 1024) return null;
        string file = Path.Combine(directory, id + ".png");
        if (File.Exists(file)) return asset(file);
        byte[] gim;
        try { gim = Inflate(compressed, 5 * 1024 * 1024); }
        catch (InvalidDataException) { return null; }
        if (gim.Length < 128 || !gim.AsSpan().StartsWith(".GIM"u8) || U16(gim, 68) != 3 || U16(gim, 70) != 0) return null;
        int width = U16(gim, 72), height = U16(gim, 74);
        if (width is < 1 or > 1024 || height is < 1 or > 1024) return null;
        // RGBA8888 scan lines are padded to 16 bytes.
        int stride = (width * 4 + 15) & ~15;
        if (gim.Length < 128 + height * stride) return null;
        var pixels = gim.AsSpan(128, height * stride).ToArray();
        for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        SaveImage(file, pixels, width, height, stride, new PngBitmapEncoder());
        return asset(file);
    }

    private static void SaveImage(string path, byte[] pixels, int width, int height, int stride, BitmapEncoder encoder)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream();
        encoder.Save(output);
        File.WriteAllBytes(path, output.GetBuffer().AsSpan(0, (int)output.Length));
    }

    private void ReadSlides(byte[] scene)
    {
        foreach (var row in Rows(scene, "RAFO"))
        {
            if (row.Tag != "file" || _pictures.Count >= 24) continue;
            var gtf = row.Data("src").Span;
            // Linear BC1 textures large enough to serve as a widescreen background.
            if (gtf.Length < 128 || gtf[24] != 0xa6 || U32(gtf, 8) != 1) continue;
            int w = U16(gtf, 32), h = U16(gtf, 34), start = U32(gtf, 16);
            if (w is < 640 or > 2048 || h is < 360 or > 1200 || w * 3 < h * 4 ||
                (w | h) % 4 != 0 || start > gtf.Length - w * h / 2) continue;
            var path = Path.Combine(directory, $"slide-{_pictures.Count:D2}.jpg");
            if (!File.Exists(path))
            {
                var pixels = DecodeBc1(gtf[start..], w, h);
                SaveImage(path, pixels, w, h, w * 4, new JpegBitmapEncoder { QualityLevel = 94 });
            }
            _pictures.Add(asset(path)!);
        }
    }

    private static byte[] DecodeBc1(ReadOnlySpan<byte> data, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Span<byte> colors = stackalloc byte[12];
        for (int y = 0; y < height; y += 4)
        for (int x = 0; x < width; x += 4, data = data[8..])
        {
            int a = BinaryPrimitives.ReadUInt16LittleEndian(data), b = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            for (int c = 0; c < 3; c++)
            {
                int shift = c == 2 ? 11 : c * 5, mask = c == 1 ? 63 : 31;
                int lo = ((a >> shift) & mask) * 255 / mask, hi = ((b >> shift) & mask) * 255 / mask;
                colors[c] = (byte)lo;
                colors[3 + c] = (byte)hi;
                colors[6 + c] = (byte)(a > b ? (2 * lo + hi) / 3 : (lo + hi) / 2);
                colors[9 + c] = (byte)(a > b ? (lo + 2 * hi) / 3 : 0);
            }
            for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++)
            {
                int offset = ((y + j) * width + x + i) * 4;
                int index = (data[4 + j] >> (2 * i)) & 3;
                colors.Slice(3 * index, 3).CopyTo(pixels.AsSpan(offset));
                pixels[offset + 3] = 255;
            }
        }
        return pixels;
    }
}
