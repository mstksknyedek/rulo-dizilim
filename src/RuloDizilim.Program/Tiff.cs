using System.Collections.Concurrent;
using System.IO.Compression;

namespace RuloDizilim.Program;

/// <summary>
/// CMYK TIFF yazar: 8 bit, LZW (yatay fark), bant bant. Bütün resim belleğe alınmaz; 5 metrelik bir dosya açık haliyle 2 GB'ı bulur.
/// </summary>
public sealed class TiffWriter : IDisposable
{
    public const int StripRows = 64;
    private readonly FileStream file;
    private readonly int width, height, dpi;
    private readonly byte[]? icc;
    private readonly List<uint> offsets = new(), counts = new();
    private Lzw[] packed = Array.Empty<Lzw>(); // tampon bellekler banttan banda yeniden kullanılır
    private int rows;

    public TiffWriter(string path, int width, int height, int dpi, byte[]? icc)
    {
        (this.width, this.height, this.dpi, this.icc) = (width, height, dpi, icc);
        file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        file.Write(new byte[] { (byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0 });
    }

    /// <summary>Sıradaki satırlar. Son bant dışında satır sayısı <see cref="StripRows"/> katı olmalı. Veri değişir.</summary>
    public void Write(byte[] cmyk, int count)
    {
        int line = width * 4, strips = (count + StripRows - 1) / StripRows;
        if (packed.Length < strips) packed = Enumerable.Range(0, strips).Select(_ => new Lzw()).ToArray();
        Parallel.For(0, strips, s =>
        {
            int from = s * StripRows, n = Math.Min(StripRows, count - from);
            for (int r = from; r < from + n; r++)
                for (int first = r * line + 4, i = first + line - 5; i >= first; i--) cmyk[i] -= cmyk[i - 4];
            packed[s].Encode(cmyk, from * line, n * line);
        });
        foreach (var p in packed.Take(strips))
        {
            offsets.Add(Position()); counts.Add((uint)p.Length);
            file.Write(p.Buffer, 0, p.Length);
        }
        rows += count;
    }

    private uint Position()
    {
        if (file.Position % 2 == 1) file.WriteByte(0);
        // Klasik TIFF'in sınırı; BigTIFF'i her baskı programı açmaz.
        return file.Position < 4_000_000_000 ? (uint)file.Position : throw new InvalidOperationException("Baskı dosyası 4 GB sınırını aşıyor. Usta ayarlarından baskı kalitesini (dpi) düşürün.");
    }

    public void Finish()
    {
        if (rows != height) throw new InvalidOperationException($"Baskı dosyası eksik: {rows}/{height} satır.");
        uint Data(byte[] b) { uint at = Position(); file.Write(b); return at; }
        byte[] Ints(IEnumerable<uint> v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] Shorts(params ushort[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        var tags = new List<(ushort Tag, ushort Type, uint Count, uint Value)>();
        void One(ushort tag, uint v, ushort type = 3) => tags.Add((tag, type, 1, v));
        One(254, 0, 4); One(256, (uint)width, 4); One(257, (uint)height, 4);
        tags.Add((258, 3, 4, Data(Shorts(8, 8, 8, 8))));
        One(259, 5); One(262, 5);
        tags.Add((273, 4, (uint)offsets.Count, offsets.Count == 1 ? offsets[0] : Data(Ints(offsets))));
        One(274, 1); One(277, 4); One(278, StripRows, 4);
        tags.Add((279, 4, (uint)counts.Count, counts.Count == 1 ? counts[0] : Data(Ints(counts))));
        uint res = Data(Ints(new[] { (uint)dpi, 1u }));
        tags.Add((282, 5, 1, res)); tags.Add((283, 5, 1, res));
        One(284, 1); One(296, 2);
        byte[] by = System.Text.Encoding.ASCII.GetBytes("Rulo Dizilim\0");
        tags.Add((305, 2, (uint)by.Length, Data(by)));
        One(317, 2); One(332, 1);
        if (icc != null) tags.Add((34675, 7, (uint)icc.Length, Data(icc)));

        uint ifd = Position();
        using (var w = new BinaryWriter(file, System.Text.Encoding.ASCII, true))
        {
            w.Write((ushort)tags.Count);
            foreach (var t in tags) { w.Write(t.Tag); w.Write(t.Type); w.Write(t.Count); w.Write(t.Value); }
            w.Write(0u);
        }
        file.Position = 4; file.Write(BitConverter.GetBytes(ifd));
        file.Flush();
    }

    public void Dispose() => file.Dispose();
}

/// <summary>TIFF'in başlığından okunan ölçü. Baskı programı da dosyanın kaç cm basılacağını buradan bilir: nokta sayısı ÷ dpi.</summary>
/// <param name="DpiX">Yazılmamışsa 0.</param>
public readonly record struct TiffSize(int Width, int Height, double DpiX, double DpiY)
{
    public double WidthCm => Width / DpiX * 2.54;
    public double HeightCm => Height / DpiY * 2.54;

    public static TiffSize Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] Take(long at, int n) { var b = new byte[n]; f.Position = at; f.ReadExactly(b); return b; }
        var head = Take(0, 8);
        long Number(byte[] b, int at, int n) { long v = 0; for (int i = 0; i < n; i++) v = v << 8 | b[at + (head[0] == 'I' ? n - 1 - i : i)]; return v; }
        long ifd = Number(head, 4, 4);
        var list = Take(ifd + 2, (int)Number(Take(ifd, 2), 0, 2) * 12);
        long w = 0, h = 0, unit = 2; double x = 0, y = 0;
        for (int i = 0; i < list.Length; i += 12)
        {
            long One() => Number(list, i + 8, Number(list, i + 2, 2) == 3 ? 2 : 4);
            double Ratio() { var b = Take(Number(list, i + 8, 4), 8); long under = Number(b, 4, 4); return under == 0 ? 0 : (double)Number(b, 0, 4) / under; }
            switch (Number(list, i, 2))
            {
                case 256: w = One(); break;
                case 257: h = One(); break;
                case 282: x = Ratio(); break;
                case 283: y = Ratio(); break;
                case 296: unit = One(); break;
            }
        }
        double k = unit == 2 ? 1 : unit == 3 ? 2.54 : 0; // inç, cm; birimsizse bilinmiyor
        return new((int)w, (int)h, x * k, y * k);
    }
}

/// <summary>TIFF'in LZW'si: yüksek bit önce, 9-12 bit, genişlik bir kod erken artar.</summary>
public sealed class Lzw
{
    private const int Size = 1 << 14;
    private readonly int[] keys = new int[Size];
    private readonly ushort[] codes = new ushort[Size];
    private ulong acc; private int held;
    public byte[] Buffer = Array.Empty<byte>();
    public int Length;

    private void Emit(int code, int bits)
    {
        acc = acc << bits | (uint)code; held += bits;
        while (held >= 8) { held -= 8; Buffer[Length++] = (byte)(acc >> held); }
    }

    public void Encode(byte[] src, int from, int count)
    {
        int worst = count + count / 2 + 64;
        if (Buffer.Length < worst) Buffer = new byte[worst]; // en kötü durumda her bayt 12 bit
        Length = 0; acc = 0; held = 0;
        Array.Clear(keys, 0, Size);
        int bits = 9, next = 258, prefix = src[from];
        Emit(256, 9);
        void Grow()
        {
            if (++next == 4094) { Emit(256, bits); Array.Clear(keys, 0, Size); next = 258; bits = 9; }
            else if (next > (1 << bits) - 1) bits++;
        }
        for (int i = from + 1, end = from + count; i < end; i++)
        {
            int key = (prefix << 8 | src[i]) + 1, h = (int)((uint)key * 2654435761u >> 18);
            while (keys[h] != 0 && keys[h] != key) h = h + 1 & Size - 1;
            if (keys[h] == key) { prefix = codes[h]; continue; }
            Emit(prefix, bits);
            keys[h] = key; codes[h] = (ushort)next;
            Grow();
            prefix = src[i];
        }
        Emit(prefix, bits); Grow(); Emit(257, bits);
        if (held > 0) Buffer[Length++] = (byte)(acc << 8 - held);
    }

    /// <summary>Açılmış veriyi akış olarak verir.</summary>
    public sealed class Reader : ReadOnlyStream
    {
        private readonly Stream from;
        private readonly ushort[] prefix = new ushort[4097];
        private readonly byte[] suffix = new byte[4097], text = new byte[4098];
        private readonly int[] length = new int[4097];
        private int acc, held, bits = 9, next = 258, last = -1, at, end;
        private bool over;

        public Reader(Stream from)
        {
            this.from = from;
            for (int i = 0; i < 256; i++) { suffix[i] = (byte)i; length[i] = 1; }
        }

        public override int Read(byte[] to, int offset, int count)
        {
            int n = 0;
            while (n < count)
            {
                if (at == end && !Next()) break;
                int k = Math.Min(end - at, count - n);
                Array.Copy(text, at, to, offset + n, k);
                at += k; n += k;
            }
            return n;
        }

        private bool Next()
        {
            while (!over)
            {
                while (held < bits)
                {
                    int b = from.ReadByte();
                    if (b < 0) { over = true; return false; }
                    acc = acc << 8 | b; held += 8;
                }
                int code = acc >> held - bits & (1 << bits) - 1;
                held -= bits; acc &= (1 << held) - 1;
                if (code == 257) break;
                if (code == 256) { bits = 9; next = 258; last = -1; continue; }
                bool fresh = last >= 0 && code == next;
                if (code > next || (code == next && !fresh) || code is 256 or 257) throw new InvalidDataException("TIFF verisi bozuk.");
                int shown = fresh ? last : code, len = length[shown];
                for (int c = shown, i = len - 1; i >= 0; i--) { text[i] = suffix[c]; c = prefix[c]; }
                if (fresh) text[len++] = text[0];
                if (last >= 0 && next < 4096)
                {
                    prefix[next] = (ushort)last; suffix[next] = text[0]; length[next] = length[last] + 1; next++;
                    if (next == (1 << bits) - 1 && bits < 12) bits++;
                }
                last = code; at = 0; end = len;
                return true;
            }
            over = true;
            return false;
        }
    }
}

public abstract class ReadOnlyStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public abstract override int Read(byte[] buffer, int offset, int count);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// CorelDRAW'un verdiği TIFF'i okuyup 256×256 karolar halinde diske açar. Böylece dönmüş işler de
/// bütün resim belleğe alınmadan hızla okunur.
/// </summary>
public sealed class TiledImage : IDisposable
{
    public const int Tile = 256;
    private const int Bytes = Tile * Tile * 4;
    private readonly FileStream raw;
    private readonly byte[] part = new byte[Bytes];
    private readonly ConcurrentDictionary<int, uint[]> cache = new();
    public int Width { get; }
    public int Height { get; }
    public byte[]? Icc { get; }
    public TiffSize Size { get; }
    private readonly int across;
    private static readonly ConcurrentBag<uint[]> spare = new();
    public static void Release() { while (spare.TryTake(out _)) { } }

    public int Cached => cache.Count;
    public void Trim() { foreach (int k in cache.Keys) if (cache.TryRemove(k, out var b)) spare.Add(b); }
    public void Dispose() => raw.Dispose();

    public uint[] TileAt(int tx, int ty) => cache.GetOrAdd(ty * across + tx, i =>
    {
        if (!spare.TryTake(out var b)) b = new uint[Tile * Tile];
        lock (part)
        {
            raw.Position = (long)i * Bytes;
            raw.ReadExactly(part);
            Buffer.BlockCopy(part, 0, b, 0, Bytes);
        }
        return b;
    });

    private sealed class Slice(FileStream f, long left) : ReadOnlyStream
    {
        private long left = left;
        public override int Read(byte[] to, int offset, int count)
        {
            int n = f.Read(to, offset, (int)Math.Min(count, left));
            left -= n; return n;
        }
    }

    private sealed class PackBits(Stream from) : ReadOnlyStream
    {
        private int literal, repeat; private byte value;
        public override int Read(byte[] to, int offset, int count)
        {
            for (int n = 0; n < count; n++)
            {
                while (literal == 0 && repeat == 0)
                {
                    int c = from.ReadByte();
                    if (c < 0) return n;
                    if (c < 128) literal = c + 1; else if (c > 128) { repeat = 257 - c; value = (byte)from.ReadByte(); }
                }
                if (literal > 0) { literal--; to[offset + n] = (byte)from.ReadByte(); } else { repeat--; to[offset + n] = value; }
            }
            return count;
        }
    }

    public TiledImage(string tiff, string rawPath)
    {
        Size = TiffSize.Read(tiff);
        using var f = new FileStream(tiff, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var head = new byte[8]; f.ReadExactly(head);
        bool little = head[0] == 'I';
        int U16(byte[] b, int at) => little ? b[at] | b[at + 1] << 8 : b[at] << 8 | b[at + 1];
        uint U32(byte[] b, int at) => little ? (uint)(U16(b, at) | U16(b, at + 2) << 16) : (uint)(U16(b, at) << 16 | U16(b, at + 2));
        if (head[0] != head[1] || head[0] is not ((byte)'I' or (byte)'M') || U16(head, 2) != 42) throw new InvalidDataException("CorelDRAW'un verdiği dosya TIFF değil.");

        f.Position = U32(head, 4);
        var two = new byte[2]; f.ReadExactly(two);
        var entries = new byte[U16(two, 0) * 12]; f.ReadExactly(entries);
        var tags = new Dictionary<int, long[]>();
        for (int i = 0; i < entries.Length; i += 12)
        {
            int tag = U16(entries, i), type = U16(entries, i + 2), size = type switch { 1 or 2 or 7 => 1, 3 => 2, 4 => 4, _ => 0 };
            long count = U32(entries, i + 4);
            if (size == 0) continue;
            var data = new byte[count * size];
            if (data.Length <= 4) Array.Copy(entries, i + 8, data, 0, data.Length); else { f.Position = U32(entries, i + 8); f.ReadExactly(data); }
            if (tag == 34675) { Icc = data; continue; }
            tags[tag] = Enumerable.Range(0, (int)count).Select(k => size switch { 1 => data[k], 2 => U16(data, k * 2), _ => (long)U32(data, k * 4) }).ToArray();
        }
        long Tag(int t, long otherwise) => tags.TryGetValue(t, out var v) && v.Length > 0 ? v[0] : otherwise;

        Width = (int)Tag(256, 0); Height = (int)Tag(257, 0); across = (Width + Tile - 1) / Tile;
        int samples = (int)Tag(277, 1), compression = (int)Tag(259, 1);
        bool predictor = Tag(317, 1) == 2;
        if (Width < 1 || Height < 1 || Tag(262, -1) != 5 || samples < 4 || Tag(258, 1) != 8 || Tag(284, 1) != 1 || !tags.ContainsKey(273) || !tags.ContainsKey(279) || compression is not (1 or 5 or 8 or 32773 or 32946))
            throw new InvalidDataException($"CorelDRAW'un verdiği TIFF beklenen türde değil: {Width}x{Height}, renk {Tag(262, -1)}, kanal {samples}, bit {Tag(258, 1)}, sıkıştırma {compression}, düzen {Tag(284, 1)}.");

        raw = new FileStream(rawPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            long perStrip = Math.Min(Tag(278, Height), Height);
            var line = new byte[Width * samples];
            var tiles = new byte[across * Bytes];
            Stream? strip = null;
            for (int y = 0; y < Height; y++)
            {
                if (y % perStrip == 0)
                {
                    int s = (int)(y / perStrip);
                    f.Position = tags[273][s];
                    var part = new BufferedStream(new Slice(f, tags[279][s]), 1 << 16);
                    if (compression is 8 or 32946) { part.ReadByte(); part.ReadByte(); } // zlib başlığı
                    strip = compression switch { 1 => part, 5 => new Lzw.Reader(part), 32773 => new PackBits(part), _ => new DeflateStream(part, CompressionMode.Decompress) };
                }
                strip!.ReadExactly(line);
                if (predictor) for (int i = samples; i < line.Length; i++) line[i] += line[i - samples];
                int row = y % Tile;
                if (samples == 4)
                    for (int t = 0; t < across; t++)
                        Buffer.BlockCopy(line, t * Tile * 4, tiles, t * Bytes + row * Tile * 4, Math.Min(Tile, Width - t * Tile) * 4);
                else
                    for (int x = 0; x < Width; x++) Buffer.BlockCopy(line, x * samples, tiles, x / Tile * Bytes + (row * Tile + x % Tile) * 4, 4);
                if (row == Tile - 1 || y == Height - 1) raw.Write(tiles, 0, tiles.Length);
            }
        }
        catch { raw.Dispose(); throw; }
    }
}
