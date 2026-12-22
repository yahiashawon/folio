using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace PdfReader.Core.Pdf;

// A small, self-contained PDF object model, parser and writer used by Folio's document-level tools
// (digital signatures, security, redaction, content editing, OCR text layers, forms, tagging, XFA, preflight).
// Rendering and ordinary annotation editing continue to go through PDFium.

public abstract class PdfObj
{
    public virtual bool IsNull => false;
}

public sealed class PdfNull : PdfObj
{
    public static readonly PdfNull Instance = new();
    private PdfNull() { }
    public override bool IsNull => true;
}

public sealed class PdfBool : PdfObj
{
    public static readonly PdfBool True = new(true);
    public static readonly PdfBool False = new(false);
    public bool Value { get; }
    private PdfBool(bool value) => Value = value;
    public static PdfBool Of(bool v) => v ? True : False;
}

public sealed class PdfNum : PdfObj
{
    public double Value { get; set; }
    public PdfNum(double value) => Value = value;
    public int Int => (int)Math.Round(Value);
    public override string ToString() => PdfWriter.FormatNumber(Value);
}

public sealed class PdfStr : PdfObj
{
    public byte[] Bytes { get; set; }
    public bool Hex { get; set; }
    public PdfStr(byte[] bytes, bool hex = false) { Bytes = bytes; Hex = hex; }
    public PdfStr(string text) : this(PdfText.Encode(text)) { }
    public string Text => PdfText.Decode(Bytes);
    public override string ToString() => Text;
}

public sealed class PdfName : PdfObj
{
    public string Value { get; set; }
    public PdfName(string value) => Value = value;
    public override string ToString() => "/" + Value;
    public static implicit operator PdfName(string s) => new(s);
}

public sealed class PdfArray : PdfObj, IEnumerable<PdfObj>
{
    public List<PdfObj> Items { get; } = new();
    public PdfArray() { }
    public PdfArray(IEnumerable<PdfObj> items) => Items.AddRange(items);
    public int Count => Items.Count;
    public PdfObj this[int i] { get => Items[i]; set => Items[i] = value; }
    public void Add(PdfObj item) => Items.Add(item);
    public IEnumerator<PdfObj> GetEnumerator() => Items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class PdfDict : PdfObj
{
    public Dictionary<string, PdfObj> Items { get; } = new(StringComparer.Ordinal);
    public PdfDict() { }
    public PdfObj? this[string key]
    {
        get => Items.TryGetValue(key, out var v) ? v : null;
        set { if (value is null) Items.Remove(key); else Items[key] = value; }
    }
    public bool ContainsKey(string key) => Items.ContainsKey(key);
    public PdfDict Set(string key, PdfObj value) { Items[key] = value; return this; }
    public PdfDict Set(string key, string value) => Set(key, new PdfStr(value));
    public PdfDict Set(string key, double value) => Set(key, new PdfNum(value));
    public PdfDict Set(string key, int value) => Set(key, new PdfNum(value));
    public PdfDict Set(string key, bool value) => Set(key, PdfBool.Of(value));
    public PdfDict SetName(string key, string name) => Set(key, new PdfName(name));
}

public sealed class PdfRef : PdfObj
{
    public int Num { get; }
    public int Gen { get; }
    public PdfRef(int num, int gen = 0) { Num = num; Gen = gen; }
    public bool Equals(PdfRef? o) => o is not null && o.Num == Num && o.Gen == Gen;
    public override bool Equals(object? obj) => obj is PdfRef r && Equals(r);
    public override int GetHashCode() => HashCode.Combine(Num, Gen);
    public override string ToString() => $"{Num} {Gen} R";
}

public sealed class PdfStream : PdfObj
{
    private byte[]? _raw;
    private readonly PdfFile? _lazyFile;
    private readonly int _lazyOffset, _lazyLength, _lazyObjNum, _lazyGen;
    private readonly bool _lazyEncrypted;

    public PdfDict Dict { get; }

    /// <summary>
    /// The raw (still encoded) stream bytes. For streams parsed from a file the bytes stay on disk until they
    /// are actually needed, so loading or rewriting a large scanned PDF does not pull every image into memory.
    /// </summary>
    public byte[] Raw
    {
        get
        {
            if (_raw is not null) return _raw;
            var raw = ReadRawUncached();
            if (raw.Length != _lazyLength) Dict["Length"] = new PdfNum(raw.Length);
            _raw = raw;
            return raw;
        }
        set { _raw = value; }
    }

    /// <summary>
    /// Reads/decrypts the raw bytes without storing them on the object. Used by the writer so rewriting or
    /// encrypting a large document keeps at most one stream in memory at a time.
    /// </summary>
    internal byte[] ReadRawUncached()
    {
        if (_raw is not null) return _raw;
        if (_lazyFile is null) return Array.Empty<byte>();
        var raw = _lazyFile.Source.ReadBytes(_lazyOffset, _lazyLength);
        if (_lazyEncrypted && _lazyFile.Decryptor is not null)
            raw = _lazyFile.Decryptor(_lazyObjNum, _lazyGen, true, raw);
        return raw;
    }

    /// <summary>Length of the raw stream bytes without forcing a lazy stream to load.</summary>
    public int RawLength => _raw?.Length ?? _lazyLength;

    internal bool CanStreamRaw => _raw is null && _lazyFile is not null && !_lazyEncrypted;

    /// <summary>Copies the raw bytes to an output stream, reading straight from the source file when possible.</summary>
    internal void CopyRawTo(Stream output)
    {
        if (_raw is not null) { output.Write(_raw, 0, _raw.Length); return; }
        if (_lazyFile is null) return;
        if (_lazyEncrypted) { var raw = ReadRawUncached(); output.Write(raw, 0, raw.Length); return; }
        _lazyFile.Source.CopyTo(output, _lazyOffset, _lazyLength);
    }

    public PdfStream(PdfDict dict, byte[] raw) { Dict = dict; _raw = raw; }

    /// <summary>
    /// Wraps the same encoded bytes as <paramref name="source"/> without loading them. Used when cloning pages
    /// (duplicate/extract/insert) so large image or font streams stay on disk until the output is written.
    /// </summary>
    internal PdfStream(PdfDict dict, PdfStream source)
    {
        Dict = dict;
        if (source._raw is not null) { _raw = source._raw; return; }
        _lazyFile = source._lazyFile;
        _lazyOffset = source._lazyOffset;
        _lazyLength = source._lazyLength;
        _lazyObjNum = source._lazyObjNum;
        _lazyGen = source._lazyGen;
        _lazyEncrypted = source._lazyEncrypted;
    }

    internal PdfStream(PdfDict dict, PdfFile file, int offset, int length, int objNum, int gen, bool encrypted)
    {
        Dict = dict;
        _lazyFile = file;
        _lazyOffset = offset;
        _lazyLength = length;
        _lazyObjNum = objNum;
        _lazyGen = gen;
        _lazyEncrypted = encrypted;
    }

    /// <summary>Decoded stream bytes (Flate, predictors, ASCII filters, RunLength).</summary>
    public byte[] Decode() => PdfFilters.Decode(this);
}

/// <summary>String helpers for PDF text strings and names.</summary>
public static class PdfText
{
    public static readonly Encoding Latin1 = Encoding.Latin1;
    public static byte[] Encode(string s)
    {
        // Non-Latin1 text is written as UTF-16BE with a BOM so any PDF reader understands it.
        if (s.Any(c => c > 0xFF)) return new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(s)).ToArray();
        return Latin1.GetBytes(s);
    }
    public static string Decode(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        return Latin1.GetString(b);
    }
}

/// <summary>PDF stream filters: FlateDecode (with PNG/TIFF predictors), ASCIIHexDecode, ASCII85Decode, RunLengthDecode, LZWDecode.</summary>
public static class PdfFilters
{
    public static byte[] Decode(PdfStream stream)
    {
        var data = stream.Raw;
        var filterObj = stream.Dict["Filter"];
        var filters = new List<string>();
        if (filterObj is PdfName n) filters.Add(n.Value);
        else if (filterObj is PdfArray arr) foreach (var it in arr) if (it is PdfName nn) filters.Add(nn.Value);
        var parms = new List<PdfDict?>();
        var dp = stream.Dict["DecodeParms"] ?? stream.Dict["DP"];
        if (dp is PdfDict d) parms.Add(d);
        else if (dp is PdfArray da) foreach (var it in da) parms.Add(it as PdfDict);
        for (int i = 0; i < filters.Count; i++)
        {
            var parm = i < parms.Count ? parms[i] : null;
            data = filters[i] switch
            {
                "FlateDecode" or "Fl" => ApplyPredictor(Inflate(data), parm),
                "ASCIIHexDecode" or "AHx" => AsciiHex(data),
                "ASCII85Decode" or "A85" => Ascii85(data),
                "RunLengthDecode" or "RL" => RunLength(data),
                "LZWDecode" or "LZW" => ApplyPredictor(Lzw(data, (int)(GetInt(parm, "EarlyChange") ?? 1)), parm),
                "Crypt" => data,
                _ => throw new PdfException("Unsupported PDF stream filter: " + filters[i]),
            };
        }
        return data;
    }

    public static long? GetInt(PdfFile? file, PdfObj? o)
    {
        if (o is PdfRef r && file is not null) o = file.Resolve(r);
        return o is PdfNum n ? (long)n.Value : null;
    }
    private static long? GetInt(PdfDict? d, string key) => d?[key] is PdfNum n ? (long)n.Value : null;

    public static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }
    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    private static byte[] ApplyPredictor(byte[] data, PdfDict? parm)
    {
        if (parm is null) return data;
        int predictor = (int)(GetInt(parm, "Predictor") ?? 1);
        if (predictor <= 1) return data;
        int colors = (int)(GetInt(parm, "Colors") ?? 1);
        int bpc = (int)(GetInt(parm, "BitsPerComponent") ?? 8);
        int columns = (int)(GetInt(parm, "Columns") ?? 1);
        int bpp = Math.Max(1, (colors * bpc + 7) / 8);
        int rowLen = (colors * bpc * columns + 7) / 8;
        if (predictor == 2)
        {
            // TIFF predictor (horizontal differencing, 8-bit components).
            if (bpc != 8) return data;
            var t = (byte[])data.Clone();
            for (int row = 0; row * rowLen < t.Length; row++)
            {
                int o = row * rowLen;
                for (int i = bpp; i < rowLen && o + i < t.Length; i++) t[o + i] = (byte)(t[o + i] + t[o + i - bpp]);
            }
            return t;
        }
        // PNG predictors: each row is prefixed by a filter byte.
        int stride = rowLen + 1;
        int rows = data.Length / stride;
        var output = new byte[rows * rowLen];
        int prev = 0;
        for (int r = 0; r < rows; r++)
        {
            int filter = data[r * stride];
            int cur = r * rowLen;
            for (int i = 0; i < rowLen; i++)
            {
                int src = r * stride + 1 + i;
                if (src >= data.Length) break;
                int raw = data[src];
                int left = i >= bpp ? output[cur + i - bpp] : 0;
                int up = r > 0 ? output[prev + i] : 0;
                int upLeft = r > 0 && i >= bpp ? output[prev + i - bpp] : 0;
                int val = filter switch
                {
                    0 => raw,
                    1 => raw + left,
                    2 => raw + up,
                    3 => raw + ((left + up) >> 1),
                    4 => raw + Paeth(left, up, upLeft),
                    _ => raw,
                };
                output[cur + i] = (byte)val;
            }
            prev = cur;
        }
        return output;
    }
    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static byte[] AsciiHex(byte[] data)
    {
        var sb = new StringBuilder();
        foreach (var b in data) { if (b == '>') break; if (!char.IsWhiteSpace((char)b)) sb.Append((char)b); }
        var s = sb.ToString();
        if (s.Length % 2 == 1) s += "0";
        var result = new byte[s.Length / 2];
        for (int i = 0; i < result.Length; i++) result[i] = byte.Parse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return result;
    }

    private static byte[] Ascii85(byte[] data)
    {
        var output = new List<byte>();
        uint tuple = 0; int count = 0;
        for (int i = 0; i < data.Length; i++)
        {
            byte c = data[i];
            if (c == '~') break;
            if (char.IsWhiteSpace((char)c)) continue;
            if (c == 'z' && count == 0) { output.AddRange(new byte[] { 0, 0, 0, 0 }); continue; }
            if (c < '!' || c > 'u') continue;
            tuple = tuple * 85 + (uint)(c - '!'); count++;
            if (count == 5)
            {
                output.Add((byte)(tuple >> 24)); output.Add((byte)(tuple >> 16)); output.Add((byte)(tuple >> 8)); output.Add((byte)tuple);
                tuple = 0; count = 0;
            }
        }
        if (count > 1)
        {
            for (int i = count; i < 5; i++) tuple = tuple * 85 + 84;
            for (int i = 0; i < count - 1; i++) output.Add((byte)(tuple >> (24 - i * 8)));
        }
        return output.ToArray();
    }

    private static byte[] RunLength(byte[] data)
    {
        var output = new List<byte>(data.Length * 2);
        int i = 0;
        while (i < data.Length)
        {
            int len = data[i++];
            if (len == 128) break;
            if (len < 128) { for (int k = 0; k <= len && i < data.Length; k++) output.Add(data[i++]); }
            else if (i < data.Length) { byte v = data[i++]; for (int k = 0; k < 257 - len; k++) output.Add(v); }
        }
        return output.ToArray();
    }

    private static byte[] Lzw(byte[] data, int earlyChange)
    {
        var output = new List<byte>();
        int bitPos = 0, codeSize = 9;
        var table = new List<byte[]>();
        void Reset()
        {
            table.Clear();
            for (int i = 0; i < 256; i++) table.Add(new[] { (byte)i });
            table.Add(Array.Empty<byte>()); table.Add(Array.Empty<byte>());
            codeSize = 9; bitPos = 0;
        }
        Reset();
        byte[]? prev = null;
        while (true)
        {
            int code = 0;
            for (int k = 0; k < codeSize; k++)
            {
                int byteIdx = bitPos >> 3, bitIdx = 7 - (bitPos & 7);
                bitPos++;
                if (byteIdx >= data.Length) return output.ToArray();
                code = (code << 1) | ((data[byteIdx] >> bitIdx) & 1);
            }
            if (code == 256) { Reset(); prev = null; continue; }
            if (code == 257) break;
            byte[] entry;
            if (code < table.Count && table[code].Length > 0) entry = table[code];
            else if (code == table.Count && prev is not null) entry = prev.Concat(new[] { prev[0] }).ToArray();
            else break;
            output.AddRange(entry);
            if (prev is not null && table.Count < 4096) table.Add(prev.Concat(new[] { entry[0] }).ToArray());
            prev = entry;
            int threshold = table.Count + earlyChange;
            if (threshold >= 512 && codeSize == 9) codeSize = 10;
            if (threshold >= 1024 && codeSize == 10) codeSize = 11;
            if (threshold >= 2048 && codeSize == 11) codeSize = 12;
        }
        return output.ToArray();
    }
}

/// <summary>Lexer/parser for PDF objects and simple content streams.</summary>
public sealed class PdfParser
{
    private readonly byte[]? _data;
    private readonly PdfSource? _source;
    public int Pos { get; set; }
    public Func<PdfRef, PdfObj?>? Resolver { get; set; }
    private readonly int _objNum, _objGen;
    private readonly Func<int, int, bool, byte[], byte[]>? _decryptor;

    private int Length => _data?.Length ?? _source!.Length;

    public PdfParser(byte[] data, int pos = 0) { _data = data; Pos = pos; }

    public PdfParser(byte[] data, int pos, int objNum, int objGen, Func<int, int, bool, byte[], byte[]>? decryptor) : this(data, pos)
    {
        _objNum = objNum; _objGen = objGen; _decryptor = decryptor;
    }

    internal PdfParser(PdfSource source, int pos = 0) { _source = source; Pos = pos; }

    internal PdfParser(PdfSource source, int pos, int objNum, int objGen, Func<int, int, bool, byte[], byte[]>? decryptor) : this(source, pos)
    {
        _objNum = objNum; _objGen = objGen; _decryptor = decryptor;
    }

    private byte At(int i) => _data is not null ? _data[i] : _source![i];

    private byte[] ReadBytes(int start, int count) => _data is not null ? _data.AsSpan(start, count).ToArray() : _source!.ReadBytes(start, count);

    private byte[] MaybeDecryptString(byte[] bytes) => _decryptor is null ? bytes : _decryptor(_objNum, _objGen, false, bytes);

    public static bool IsWhitespace(byte b) => b == 0 || b == 9 || b == 10 || b == 12 || b == 13 || b == 32;
    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
    public static bool IsRegular(byte b) => !IsWhitespace(b) && !IsDelimiter(b);

    public void SkipWhitespace()
    {
        while (Pos < Length)
        {
            byte b = At(Pos);
            if (IsWhitespace(b)) { Pos++; continue; }
            if (b == '%') { while (Pos < Length && At(Pos) != 10 && At(Pos) != 13) Pos++; continue; }
            break;
        }
    }

    public string ReadKeyword()
    {
        SkipWhitespace();
        int start = Pos;
        while (Pos < Length && IsRegular(At(Pos))) Pos++;
        return Encoding.ASCII.GetString(ReadBytes(start, Pos - start));
    }

    /// <summary>Peeks the next token; returns null at end.</summary>
    public string? PeekToken()
    {
        int save = Pos;
        var tok = ReadKeyword();
        Pos = save;
        return string.IsNullOrEmpty(tok) ? (Pos < Length ? At(Pos).ToString() : null) : tok;
    }

    public PdfObj? ReadObject(int depth = 0)
    {
        if (depth > 100) throw new PdfException("PDF object nesting is too deep.");
        SkipWhitespace();
        if (Pos >= Length) return null;
        byte b = At(Pos);
        if (b == '/') return ReadName();
        if (b == '(') return ReadLiteralString();
        if (b == '<')
        {
            if (Pos + 1 < Length && At(Pos + 1) == '<') return ReadDictionaryOrStreamRef(out _);
            return ReadHexString();
        }
        if (b == '[') return ReadArray();
        if (b == ']' || b == '>' || b == ')') { Pos++; return null; }
        if (b == '{' || b == '}') { Pos++; return null; }
        return ReadKeywordObject();
    }

    public PdfName ReadName()
    {
        Pos++; // slash
        var sb = new StringBuilder();
        while (Pos < Length && IsRegular(At(Pos)))
        {
            byte c = At(Pos++);
            if (c == '#' && Pos + 1 < Length && TryHex(At(Pos), out int h1) && TryHex(At(Pos + 1), out int h2)) { sb.Append((char)(h1 * 16 + h2)); Pos += 2; }
            else sb.Append((char)c);
        }
        return new PdfName(sb.ToString());
    }

    private static bool TryHex(byte b, out int v)
    {
        if (b >= '0' && b <= '9') { v = b - '0'; return true; }
        if (b >= 'a' && b <= 'f') { v = b - 'a' + 10; return true; }
        if (b >= 'A' && b <= 'F') { v = b - 'A' + 10; return true; }
        v = 0; return false;
    }

    private PdfStr ReadLiteralString()
    {
        Pos++; // (
        var bytes = new List<byte>();
        int nesting = 1;
        while (Pos < Length)
        {
            byte c = At(Pos++);
            if (c == '\\')
            {
                if (Pos >= Length) break;
                byte e = At(Pos++);
                switch (e)
                {
                    case (byte)'n': bytes.Add(10); break;
                    case (byte)'r': bytes.Add(13); break;
                    case (byte)'t': bytes.Add(9); break;
                    case (byte)'b': bytes.Add(8); break;
                    case (byte)'f': bytes.Add(12); break;
                    case (byte)'(': bytes.Add((byte)'('); break;
                    case (byte)')': bytes.Add((byte)')'); break;
                    case (byte)'\\': bytes.Add((byte)'\\'); break;
                    case 13: if (Pos < Length && At(Pos) == 10) Pos++; break;
                    case 10: break;
                    default:
                        if (e >= '0' && e <= '7')
                        {
                            int val = e - '0';
                            for (int k = 0; k < 2 && Pos < Length && At(Pos) >= '0' && At(Pos) <= '7'; k++) val = val * 8 + (At(Pos++) - '0');
                            bytes.Add((byte)val);
                        }
                        else bytes.Add(e);
                        break;
                }
            }
            else if (c == '(') { nesting++; bytes.Add(c); }
            else if (c == ')') { nesting--; if (nesting == 0) break; bytes.Add(c); }
            else if (c == 13) { bytes.Add(10); if (Pos < Length && At(Pos) == 10) Pos++; }
            else bytes.Add(c);
        }
        var result = bytes.ToArray();
        return new PdfStr(MaybeDecryptString(result));
    }

    private PdfStr ReadHexString()
    {
        Pos++; // <
        var nibbles = new List<byte>();
        while (Pos < Length)
        {
            byte c = At(Pos++);
            if (c == '>') break;
            if (IsWhitespace(c)) continue;
            if (TryHex(c, out int v)) nibbles.Add((byte)v);
        }
        if (nibbles.Count % 2 == 1) nibbles.Add(0);
        var bytes = new byte[nibbles.Count / 2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((nibbles[i * 2] << 4) | nibbles[i * 2 + 1]);
        return new PdfStr(MaybeDecryptString(bytes), true);
    }

    private PdfArray ReadArray()
    {
        Pos++; // [
        var arr = new PdfArray();
        while (true)
        {
            SkipWhitespace();
            if (Pos >= Length) break;
            if (At(Pos) == ']') { Pos++; break; }
            int before = Pos;
            var obj = ReadObject();
            if (obj is not null) arr.Add(obj);
            if (Pos == before) Pos++;
        }
        return arr;
    }

    private PdfDict ReadDictionaryOrStreamRef(out bool isStreamStart)
    {
        isStreamStart = false;
        Pos += 2; // <<
        var dict = new PdfDict();
        while (true)
        {
            SkipWhitespace();
            if (Pos + 1 < Length && At(Pos) == '>' && At(Pos + 1) == '>') { Pos += 2; break; }
            if (Pos >= Length) break;
            if (At(Pos) != '/') { Pos++; continue; }
            var name = ReadName().Value;
            var value = ReadObject();
            if (value is not null) dict[name] = value;
        }
        return dict;
    }

    private PdfObj ReadKeywordObject()
    {
        int start = Pos;
        var kw = ReadKeyword();
        if (kw.Length == 0) { Pos++; return PdfNull.Instance; }
        switch (kw)
        {
            case "true": return PdfBool.True;
            case "false": return PdfBool.False;
            case "null": return PdfNull.Instance;
        }
        // Number or reference "n g R".
        if (double.TryParse(kw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
        {
            if (!kw.Contains('.'))
            {
                int save = Pos;
                SkipWhitespace();
                int gStart = Pos;
                var kw2 = ReadKeyword();
                if (int.TryParse(kw2, out int gen))
                {
                    SkipWhitespace();
                    var kw3 = ReadKeyword();
                    if (kw3 == "R" && int.TryParse(kw, out int objNum))
                    {
                        // Nested indirect references stay as references; use PdfFile.Resolve to follow them.
                        return new PdfRef(objNum, gen);
                    }
                }
                Pos = save;
            }
            return new PdfNum(num);
        }
        // Unknown keyword: return as name-like token to let callers handle it.
        Pos = start;
        return PdfNull.Instance;
    }


    /// <summary>Reads a value from a dictionary-like context, resolving indirect references through the supplied file.</summary>
    public PdfObj? ReadObjectResolved(PdfFile? file)
    {
        Resolver = file is null ? null : file.ResolveForParser;
        return ReadObject();
    }
}

/// <summary>An entirely parsed PDF file: trailer, object table and object graph.</summary>
public sealed class PdfFile : IDisposable
{
    private readonly PdfSource _source;
    /// <summary>File length in bytes.</summary>
    public int Length => _source.Length;
    internal PdfSource Source => _source;
    public double Version { get; set; } = 1.7;
    public Dictionary<int, PdfObj> Objects { get; } = new();
    public Dictionary<int, int> Generations { get; } = new();
    public PdfDict Trailer { get; private set; } = new();
    public int LastXrefOffset { get; private set; }
    public bool IsEncrypted { get; private set; }
    public bool WasOwnerUnlocked { get; private set; }
    public string? InfoProducer { get; private set; }
    public Func<int, int, bool, byte[], byte[]>? Decryptor { get; private set; }
    private int _encryptObjNum = -1;
    private sealed class XrefEntry { public int Type, Offset, Gen, StreamObj, Index; }
    private readonly Dictionary<int, XrefEntry> _xref = new();
    private readonly Dictionary<int, PdfObj> _cache = new();
    private readonly Dictionary<int, bool> _decryptSkip = new();

    private PdfFile(PdfSource source) { _source = source; }

    public static PdfFile Load(string path, string? password = null)
    {
        var source = PdfSource.Open(path);
        try
        {
            var file = new PdfFile(source);
            file.ParseStructure(password);
            return file;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    public static PdfFile Load(byte[] data, string? password = null)
    {
        var file = new PdfFile(PdfSource.FromBytes(data));
        file.ParseStructure(password);
        return file;
    }

    public static PdfFile CreateEmpty() { var f = new PdfFile(PdfSource.FromBytes(Array.Empty<byte>())); f.Objects[1] = new PdfDict().SetName("Type", "Catalog"); f.Trailer["Root"] = new PdfRef(1); return f; }

    public void Dispose() => _source.Dispose();

    /// <summary>Reads any byte range without loading the whole file.</summary>
    public byte[] ReadBytes(int offset, int count) => _source.ReadBytes(offset, count);

    /// <summary>True when every byte from <paramref name="from"/> to the end of the file is PDF whitespace.</summary>
    public bool IsWhitespaceToEnd(long from) => _source.IsWhitespaceToEnd(from);

    /// <summary>Offsets of objects that live in the original file, for incremental updates.</summary>
    public Dictionary<int, long> GetSourceOffsets()
    {
        var result = new Dictionary<int, long>();
        foreach (var kv in _xref)
            if (kv.Key > 0 && kv.Value.Type == 1) result[kv.Key] = kv.Value.Offset;
        return result;
    }

    public PdfObj? Resolve(PdfObj? obj)
    {
        int guard = 0;
        while (obj is PdfRef r && guard++ < 32) obj = GetObject(r.Num);
        return obj;
    }

    internal PdfObj? ResolveForParser(PdfRef r) => GetObject(r.Num); // strings inside resolved objects are already decrypted

    public PdfDict? Dict(PdfObj? obj) => Resolve(obj) as PdfDict;

    public PdfObj? GetObject(int num)
    {
        if (_cache.TryGetValue(num, out var cached)) return cached;
        if (Objects.TryGetValue(num, out var loaded)) return loaded;
        if (!_xref.TryGetValue(num, out var entry)) return null;
        PdfObj? obj = null;
        try
        {
            if (entry.Type == 1)
            {
                if (entry.Offset < 0 || entry.Offset >= _source.Length) return null;
                obj = ParseIndirectObjectAt(entry.Offset, num, entry.Gen);
            }
            else if (entry.Type == 2)
            {
                obj = DecodeFromObjectStream(entry.StreamObj, entry.Index, num);
            }
        }
        catch (PdfException) { throw; }
        catch { obj = null; }
        if (obj is null) obj = PdfNull.Instance;
        _cache[num] = obj;
        Objects[num] = obj;
        Generations.TryAdd(num, entry.Gen);
        return obj;
    }

    /// <summary>Removes every object that is no longer reachable from the trailer so rewrites do not leak removed content.</summary>
    public void CollectGarbage()
    {
        LoadAllObjects();
        var reachable = new HashSet<int>();
        var stack = new Stack<PdfObj>();
        void Push(PdfObj? o) { if (o is not null) stack.Push(o); }
        foreach (var kv in Trailer.Items)
            if (kv.Key is not ("Prev" or "XRefStm" or "Size")) Push(kv.Value);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            switch (o)
            {
                case PdfRef r:
                    if (reachable.Add(r.Num) && Objects.TryGetValue(r.Num, out var target)) stack.Push(target);
                    break;
                case PdfArray a: foreach (var it in a.Items) Push(it); break;
                case PdfDict d: foreach (var kv in d.Items) Push(kv.Value); break;
                case PdfStream s: Push(s.Dict); break;
            }
        }
        foreach (var k in Objects.Keys.Where(k => !reachable.Contains(k)).ToList())
        {
            Objects.Remove(k);
            _cache.Remove(k);
            Generations.Remove(k);
        }
        foreach (var k in _xref.Keys.Where(k => k > 0 && !reachable.Contains(k)).ToList()) _xref.Remove(k);
    }

    /// <summary>Forces every cross-referenced object to be parsed so a full rewrite includes the complete document.</summary>
    public void LoadAllObjects()
    {
        foreach (var kv in _xref)
            if (kv.Key > 0 && kv.Value.Type != 0 && !Objects.ContainsKey(kv.Key)) GetObject(kv.Key);
    }

    /// <summary>Highest object number mentioned by the object table, xref map or trailer /Size.</summary>
    public int MaxObjectNumber()
    {
        int max = 0;
        foreach (var k in Objects.Keys) if (k > max) max = k;
        foreach (var k in _xref.Keys) if (k > max) max = k;
        if (Trailer["Size"] is PdfNum s) max = Math.Max(max, (int)s.Value - 1);
        return max;
    }

    public bool IsEncryptedObject(int objNum) => IsEncrypted && objNum != _encryptObjNum && _decryptSkip.GetValueOrDefault(objNum) == false;

    private void ParseStructure(string? password)
    {
        // Header / version
        var head = _source.Ascii(0, Math.Min(Length, 1024));
        int vpos = head.IndexOf("%PDF-", StringComparison.Ordinal);
        if (vpos < 0) throw new PdfException("Not a PDF file.");
        var verStr = new string(head.Skip(vpos + 5).TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
        double.TryParse(verStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var ver);
        Version = ver;

        // startxref from the tail
        int tailLen = Math.Min(Length, 4096);
        string tail = _source.Ascii(Length - tailLen, tailLen);
        int sx = tail.LastIndexOf("startxref", StringComparison.Ordinal);
        if (sx < 0) throw new PdfException("The PDF has no startxref pointer.");
        string after = tail.Substring(sx + 9);
        var digits = new string(after.SkipWhile(c => char.IsWhiteSpace(c)).TakeWhile(char.IsDigit).ToArray());
        if (!int.TryParse(digits, out int xrefOffset) || xrefOffset <= 0 || xrefOffset >= Length)
            throw new PdfException("The PDF cross-reference table is invalid.");
        LastXrefOffset = xrefOffset;

        PdfDict? firstTrailer = null;
        var visited = new HashSet<int>();
        int offset = xrefOffset;
        while (offset > 0 && offset < Length && visited.Add(offset))
        {
            var (trailer, prev) = ReadXrefSection(offset);
            firstTrailer ??= trailer;
            if (trailer["XRefStm"] is PdfNum xs) { try { ReadXrefSection((int)xs.Value); } catch { } }
            // merge trailer keys not already set (newest section wins)
            if (!ReferenceEquals(trailer, firstTrailer))
                foreach (var kv in trailer.Items) if (!firstTrailer.ContainsKey(kv.Key)) firstTrailer[kv.Key] = kv.Value;
            offset = prev;
        }
        Trailer = firstTrailer ?? new PdfDict();

        // Objects already loaded while parsing xref streams were not decrypted; invalidate those caches if encryption follows.
        var encObj = Trailer["Encrypt"];
        if (encObj is not null)
        {
            IsEncrypted = true;
            PdfRef? encRef = encObj as PdfRef;
            _encryptObjNum = encRef?.Num ?? -1;
            PdfDict? encDict = encRef is not null ? GetObject(encRef.Num) as PdfDict : encObj as PdfDict;
            if (encDict is null) throw new PdfException("The PDF encryption dictionary is missing.");
            var handler = StandardSecurityHandler.Create(this, encDict, password);
            Decryptor = handler.Decrypt;
            WasOwnerUnlocked = handler.OwnerUnlocked;
            _decryptSkip[1] = false;
            // Drop cached objects so that all strings/streams are decrypted on next access.
            _cache.Clear();
            Objects.Clear();
            if (encRef is not null) Objects[encRef.Num] = encDict;
        }
    }

    private (PdfDict trailer, int prev) ReadXrefSection(int offset)
    {
        var p = new PdfParser(_source, offset);
        p.SkipWhitespace();
        int save = p.Pos;
        string kw = p.ReadKeyword();
        if (kw == "xref")
        {
            int tpos = _source.IndexOf("trailer", save + 4);
            if (tpos < 0) throw new PdfException("The PDF cross-reference table has no trailer.");
            p.Pos = save + 4;
            while (p.Pos < tpos)
            {
                p.SkipWhitespace();
                if (p.Pos >= tpos) break;
                string a = p.ReadKeyword();
                string b = p.ReadKeyword();
                if (!int.TryParse(a, out int startObj) || !int.TryParse(b, out int count)) break;
                for (int i = 0; i < count; i++)
                {
                    string offTok = p.ReadKeyword(), genTok = p.ReadKeyword(), kind = p.ReadKeyword();
                    if (!int.TryParse(offTok, out int o) || !int.TryParse(genTok, out int g)) continue;
                    int num = startObj + i;
                    if (_xref.ContainsKey(num)) continue;
                    if (kind == "n") _xref[num] = new XrefEntry { Type = 1, Offset = o, Gen = g };
                    else _xref[num] = new XrefEntry { Type = 0 };
                }
            }
            p.Pos = tpos + 7;
            var dict = p.ReadObject() as PdfDict ?? new PdfDict();
            int prev = dict["Prev"] is PdfNum pn ? (int)pn.Value : 0;
            return (dict, prev);
        }
        else
        {
            // Cross-reference stream object at this offset.
            p.Pos = save;
            var obj = ReadIndirectAt(p, null, out int streamNum, out _);
            if (obj is not PdfStream xs || xs.Dict["Type"] is not PdfName tn || tn.Value != "XRef")
                throw new PdfException("Invalid cross-reference stream.");
            _decryptSkip[streamNum] = true;
            DecodeXrefStream(xs, streamNum);
            int prev = xs.Dict["Prev"] is PdfNum pn ? (int)pn.Value : 0;
            return (xs.Dict, prev);
        }
    }

    private void DecodeXrefStream(PdfStream xs, int objNum)
    {
        var d = xs.Dict;
        var w = (d["W"] as PdfArray)?.Items.Select(x => (int)((PdfNum)x).Value).ToArray() ?? new[] { 1, 2, 1 };
        var size = (int)((d["Size"] as PdfNum)?.Value ?? 0);
        int[] index;
        if (d["Index"] is PdfArray ia) index = ia.Items.Select(x => (int)((PdfNum)x).Value).ToArray();
        else index = new[] { 0, size };
        var raw = PdfFilters.Decode(xs);
        int pos = 0, rowLen = w.Sum();
        for (int s = 0; s + 1 < index.Length; s += 2)
        {
            int start = index[s], count = index[s + 1];
            for (int i = 0; i < count && pos + rowLen <= raw.Length; i++)
            {
                int type = w[0] == 0 ? 1 : ReadBE(raw, pos, w[0]);
                int f2 = w[1] == 0 ? 0 : ReadBE(raw, pos + w[0], w[1]);
                int f3 = w[2] == 0 ? 0 : ReadBE(raw, pos + w[0] + w[1], w[2]);
                pos += rowLen;
                int num = start + i;
                if (_xref.ContainsKey(num)) continue;
                if (type == 1) _xref[num] = new XrefEntry { Type = 1, Offset = f2, Gen = f3 };
                else if (type == 2) _xref[num] = new XrefEntry { Type = 2, StreamObj = f2, Index = f3 };
                else _xref[num] = new XrefEntry { Type = 0 };
            }
        }
    }
    private static int ReadBE(byte[] b, int off, int len)
    {
        int v = 0;
        for (int i = 0; i < len; i++) v = (v << 8) | b[off + i];
        return v;
    }

    private PdfObj? ParseIndirectObjectAt(int offset, int expectNum, int expectGen)
    {
        var p = new PdfParser(_source, offset);
        int num = -1, gen = 0;
        var obj = ReadIndirectAt(p, null, out num, out gen);
        return obj;
    }

    private PdfObj? ReadIndirectAt(PdfParser p, Func<PdfRef, PdfObj?>? resolver, out int objNum, out int objGen)
    {
        p.SkipWhitespace();
        string n = p.ReadKeyword(); string g = p.ReadKeyword(); string o = p.ReadKeyword();
        objNum = int.TryParse(n, out var nn) ? nn : -1;
        objGen = int.TryParse(g, out var gg) ? gg : 0;
        if (o != "obj") return null;
        bool encrypted = IsEncrypted && objNum != _encryptObjNum;
        // Parse the value with decryption active for this object.
        var reader = new PdfParser(_source, p.Pos, objNum, objGen, encrypted ? Decryptor : null);
        var value = reader.ReadObject();
        p.Pos = reader.Pos;
        if (value is PdfDict dict)
        {
            int save = p.Pos;
            p.SkipWhitespace();
            string kw = p.ReadKeyword();
            if (kw == "stream")
            {
                // stream data starts after CRLF or LF
                if (p.Pos < Length && _source[p.Pos] == 13) p.Pos++;
                if (p.Pos < Length && _source[p.Pos] == 10) p.Pos++;
                int start = p.Pos;
                int length = -1;
                var lenObj = dict["Length"];
                if (lenObj is PdfRef lr) lenObj = GetObject(lr.Num);
                if (lenObj is PdfNum ln && ln.Value >= 0) length = (int)ln.Value;
                int end = -1;
                if (length >= 0 && start + length <= Length)
                {
                    int q = start + length;
                    while (q < Length && (_source[q] == 13 || _source[q] == 10 || _source[q] == 32)) q++;
                    if (q + 8 <= Length && _source.Ascii(q, 9) == "endstream") end = start + length;
                }
                if (end < 0)
                {
                    int es = _source.IndexOf("endstream", start);
                    if (es < 0) es = Length;
                    end = es;
                    if (end > start && _source[end - 1] == 10) end--;
                    if (end > start && _source[end - 1] == 13) end--;
                }
                length = Math.Max(0, end - start);
                // Encryption applies to streams except XRef streams and the Encrypt dictionary.
                bool encryptedStream = encrypted && Decryptor is not null && !(dict["Type"] is PdfName tn && tn.Value == "XRef");
                var stream = new PdfStream(dict, this, start, length, objNum, objGen, encryptedStream);
                dict["Length"] = new PdfNum(length);
                p.Pos = Math.Min(Length, end);
                return stream;
            }
            p.Pos = save;
            return value;
        }
        return value;
    }

    private sealed class DecryptingParser : IDisposable
    {
        public void Dispose() { }
    }

    private PdfObj? DecodeFromObjectStream(int streamObj, int index, int wantNum)
    {
        var streamObjResolved = GetObject(streamObj) as PdfStream;
        if (streamObjResolved is null) return null;
        var data = PdfFilters.Decode(streamObjResolved);
        int n = (int)((streamObjResolved.Dict["N"] as PdfNum)?.Value ?? 0);
        int first = (int)((streamObjResolved.Dict["First"] as PdfNum)?.Value ?? 0);
        var p = new PdfParser(data, 0);
        var offsets = new List<(int num, int off)>();
        for (int i = 0; i < n; i++)
        {
            string a = p.ReadKeyword(), b = p.ReadKeyword();
            if (int.TryParse(a, out int on) && int.TryParse(b, out int oo)) offsets.Add((on, oo));
        }
        // ObjStm contents are not separately encrypted (the containing stream was decrypted as a whole).
        for (int i = 0; i < offsets.Count; i++)
        {
            var obj = new PdfParser(data, first + offsets[i].off).ReadObject();
            if (offsets[i].num == wantNum) return obj;
            if (obj is not null && !_cache.ContainsKey(offsets[i].num)) { _cache[offsets[i].num] = obj; Objects[offsets[i].num] = obj; }
        }
        return null;
    }

    // ------------------------------------------------------------------ navigation

    public PdfDict? Catalog => Dict(Trailer["Root"]);
    public PdfDict? Info => Dict(Trailer["Info"]);

    public List<PdfDict> GetPages()
    {
        var list = new List<PdfDict>();
        var root = Catalog?["Pages"] as PdfDict ?? Dict(Catalog?["Pages"]);
        if (root is null) return list;
        var seen = new HashSet<int>();
        void Walk(PdfDict node, PdfObj? nodeRef)
        {
            if (nodeRef is PdfRef r && !seen.Add(r.Num)) return;
            var type = (node["Type"] as PdfName)?.Value;
            var kids = Resolve(node["Kids"]) as PdfArray;
            if (type == "Pages" && kids is not null)
            {
                foreach (var kid in kids.Items)
                {
                    var kd = Resolve(kid) as PdfDict;
                    if (kd is not null) Walk(kd, kid);
                }
            }
            else list.Add(node);
        }
        Walk(root, Catalog?["Pages"]);
        return list;
    }

    public int GetPageObjectNumber(int pageIndex)
    {
        // Find the page's indirect reference through the page tree (needed when editing page dictionaries).
        var rootRef = Catalog?["Pages"];
        var seen = new HashSet<int>();
        int count = 0;
        PdfRef? found = null;
        PdfDict? Find(PdfObj? nodeRef)
        {
            if (nodeRef is PdfRef r && !seen.Add(r.Num)) return null;
            var node = Resolve(nodeRef) as PdfDict;
            if (node is null) return null;
            var type = (node["Type"] as PdfName)?.Value;
            var kids = Resolve(node["Kids"]) as PdfArray;
            if (type == "Pages" && kids is not null)
            {
                foreach (var kid in kids.Items) { var res = Find(kid); if (res is not null) return res; }
                return null;
            }
            if (count++ == pageIndex) { found = nodeRef as PdfRef; return node; }
            return null;
        }
        Find(rootRef);
        return found?.Num ?? -1;
    }

    public PdfDict? GetPageResources(PdfDict page)
    {
        var res = Resolve(page["Resources"]) as PdfDict;
        if (res is not null) return res;
        var parent = page["Parent"];
        int guard = 0;
        while (parent is not null && guard++ < 32)
        {
            var pd = Resolve(parent) as PdfDict;
            if (pd is null) break;
            var pr = Resolve(pd["Resources"]) as PdfDict;
            if (pr is not null) return pr;
            parent = pd["Parent"];
        }
        return null;
    }

    public (double W, double H) GetPageSize(PdfDict page)
    {
        var mb = Resolve(page["MediaBox"]) as PdfArray;
        var box = mb ?? Resolve(page["CropBox"]) as PdfArray;
        if (box is null || box.Count < 4) return (612, 792);
        double x0 = Num(box[0]), y0 = Num(box[1]), x1 = Num(box[2]), y1 = Num(box[3]);
        // Inherit from parent if missing handled by PDFium; here fall back to parent lookup.
        if (mb is null)
        {
            var parent = page["Parent"]; int guard = 0;
            while (box is null && parent is not null && guard++ < 32)
            {
                var pd = Resolve(parent) as PdfDict; if (pd is null) break;
                box = Resolve(pd["MediaBox"]) as PdfArray; parent = pd["Parent"];
            }
            if (box is not null) { x0 = Num(box[0]); y0 = Num(box[1]); x1 = Num(box[2]); y1 = Num(box[3]); }
        }
        return (Math.Abs(x1 - x0), Math.Abs(y1 - y0));
    }

    public static double Num(PdfObj? o) => o is PdfNum n ? n.Value : 0;

    // ------------------------------------------------------------------ mutation helpers

    public int AddObject(PdfObj obj)
    {
        int num = 1;
        foreach (var k in Objects.Keys.Concat(_xref.Keys)) if (k >= num) num = k + 1;
        Objects[num] = obj;
        Generations[num] = 0;
        _cache[num] = obj;
        return num;
    }
    public void SetObject(int num, PdfObj obj) { Objects[num] = obj; _cache[num] = obj; Generations.TryAdd(num, 0); }

    public PdfDict EnsureCatalogDict()
    {
        if (Catalog is { } c) return c;
        var cat = new PdfDict().SetName("Type", "Catalog");
        if (Trailer["Root"] is PdfRef r) { SetObject(r.Num, cat); return cat; }
        int num = AddObject(cat); Trailer["Root"] = new PdfRef(num); return cat;
    }

    public PdfDict EnsureAcroForm()
    {
        var cat = EnsureCatalogDict();
        if (cat["AcroForm"] is PdfRef ar && GetObject(ar.Num) is PdfDict ad) return ad;
        if (cat["AcroForm"] is PdfDict d) return d;
        var form = new PdfDict().Set("Fields", new PdfArray());
        int num = AddObject(form);
        cat["AcroForm"] = new PdfRef(num);
        return form;
    }

    /// <summary>Gets the page's /Annots array, creating it (and inheriting/copying it into the page) when needed.</summary>
    public PdfArray EnsurePageAnnots(PdfDict page)
    {
        if (page["Annots"] is PdfArray arr) return arr;
        if (page["Annots"] is PdfRef ar && Resolve(ar) is PdfArray a) return a;
        var created = new PdfArray();
        page["Annots"] = created;
        return created;
    }

    public int ToPdfRef(PdfDict page) => -1;
}

/// <summary>Writer that serializes a PdfFile, optionally with standard security encryption (AES-256 R6, AES-128 R4, RC4-128 R4).</summary>
public static class PdfWriter
{
    public static string FormatNumber(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
        if (Math.Abs(v - Math.Round(v)) < 1e-9) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
        return v.ToString("0.#####", CultureInfo.InvariantCulture);
    }

    public static void WriteFull(PdfFile file, string path, SecurityOptions? security = null)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Write to a sibling temporary file, then move it into place. This keeps the original intact if the
        // rewrite fails midway and lets the source file be read lazily even when output == input.
        string tmp = Path.Combine(dir ?? ".", "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".folio-tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16))
                WriteFullCore(file, fs, security);
            MoveIntoPlace(tmp, full);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Moves a finished temporary file onto its destination. If another reader still holds the destination open
    /// with delete sharing (a lazy parser, for example), File.Move's overwrite can be refused on Windows; in that
    /// case the destination name is freed first and the already-complete temporary is moved in.
    /// </summary>
    internal static void MoveIntoPlace(string sourcePath, string destinationPath)
    {
        try
        {
            File.Move(sourcePath, destinationPath, true);
            return;
        }
        catch (UnauthorizedAccessException) when (File.Exists(destinationPath) && File.Exists(sourcePath))
        {
        }
        catch (IOException) when (File.Exists(destinationPath) && File.Exists(sourcePath))
        {
        }
        File.Delete(destinationPath);
        File.Move(sourcePath, destinationPath);
    }

    public static void WriteFull(PdfFile file, Stream output, SecurityOptions? security = null)
    {
        if (output.CanSeek && output.CanWrite)
        {
            WriteFullCore(file, output, security);
            return;
        }
        // Non-seekable destination: assemble in a temporary file, then stream it out.
        string tmp = Path.Combine(Path.GetTempPath(), "folio-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16))
                WriteFullCore(file, fs, security);
            using var read = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read);
            read.CopyTo(output);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static void WriteFullCore(PdfFile file, Stream ms, SecurityOptions? security)
    {
        file.LoadAllObjects();
        StandardSecurityHandler? encryptor = null;
        int encryptObjNum = -1;
        if (security is not null && security.Enabled)
        {
            encryptor = StandardSecurityHandler.CreateForEncryption(file, security);
            encryptObjNum = encryptor.EncryptObjectNumber;
        }
        // Object numbers: all known objects.
        var numbers = file.Objects.Keys.Where(n => n > 0).OrderBy(n => n).ToList();
        var maxNum = numbers.Count > 0 ? numbers.Max() : 0;
        if (encryptor is not null && !numbers.Contains(encryptObjNum))
        {
            numbers.Add(encryptObjNum);
            numbers.Sort();
            if (encryptObjNum > maxNum) maxNum = encryptObjNum;
        }
        int size = maxNum + 1;

        // Stream straight to the seekable destination; offsets are relative to where this PDF starts.
        long start = ms.Position;
        void Ascii(string s) { var b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }
        double ver = encryptor is not null ? Math.Max(file.Version, 1.7) : file.Version;
        Ascii("%PDF-" + ver.ToString("0.0", CultureInfo.InvariantCulture) + "\n");
        // Binary comment marker keeps tools from treating the file as text.
        ms.Write(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, 10 }, 0, 6);

        var offsets = new Dictionary<int, long>();
        foreach (int num in numbers)
        {
            offsets[num] = ms.Position - start;
            if (num == encryptObjNum && encryptor is not null)
            {
                Ascii($"{num} 0 obj\n");
                var dict = encryptor.EncryptDictionary;
                WriteObject(ms, dict, null, num, 0);
                Ascii("\nendobj\n");
                continue;
            }
            var obj = num == encryptObjNum ? encryptor!.EncryptDictionary : file.Objects[num];
            Ascii($"{num} 0 obj\n");
            WriteObject(ms, obj, encryptor, num, 0);
            Ascii("\nendobj\n");
        }

        long xrefPos = ms.Position - start;
        Ascii($"xref\n0 {size}\n");
        Ascii("0000000000 65535 f \n");
        for (int i = 1; i < size; i++)
        {
            if (offsets.TryGetValue(i, out var off)) Ascii($"{off:0000000000} 00000 n \n");
            else Ascii("0000000000 65535 f \n");
        }
        var trailer = new PdfDict();
        foreach (var kv in file.Trailer.Items)
            if (kv.Key is not ("Prev" or "XRefStm" or "Encrypt" or "Size" or "Length" or "Filter" or "DecodeParms" or "W" or "Index" or "Type")) trailer[kv.Key] = kv.Value;
        trailer["Size"] = new PdfNum(size);
        if (encryptor is not null)
        {
            trailer["Encrypt"] = new PdfRef(encryptObjNum);
            trailer["ID"] = new PdfArray(new PdfObj[] { new PdfStr(encryptor.FileId, true), new PdfStr(encryptor.FileId, true) });
        }
        Ascii("trailer\n");
        WriteObject(ms, trailer, null, 0, 0);
        Ascii($"\nstartxref\n{xrefPos}\n%%EOF\n");
    }

    internal static void WriteObject(Stream s, PdfObj? obj, StandardSecurityHandler? enc, int objNum, int gen)
    {
        void W(string t) { var b = Encoding.ASCII.GetBytes(t); s.Write(b, 0, b.Length); }
        switch (obj)
        {
            case null:
            case PdfNull: W("null"); break;
            case PdfBool b: W(b.Value ? "true" : "false"); break;
            case PdfNum n: W(FormatNumber(n.Value)); break;
            case PdfName nm: W("/" + EscapeName(nm.Value)); break;
            case PdfRef r: W($"{r.Num} {r.Gen} R"); break;
            case PdfStr str:
                var bytes = str.Bytes;
                if (enc is not null && objNum != enc.EncryptObjectNumber) bytes = enc.Encrypt(objNum, gen, false, bytes);
                WriteString(s, bytes, str.Hex); break;
            case PdfArray arr:
                W("[");
                for (int i = 0; i < arr.Count; i++) { if (i > 0) W(" "); WriteObject(s, arr[i], enc, objNum, gen); }
                W("]"); break;
            case PdfDict dict:
                W("<<"); bool first = true;
                foreach (var kv in dict.Items)
                {
                    if (!first) W(" "); first = false;
                    W("/" + EscapeName(kv.Key) + " ");
                    WriteObject(s, kv.Value, enc, objNum, gen);
                }
                W(">>"); break;
            case PdfStream st:
                if (enc is null && st.CanStreamRaw)
                {
                    // Copy untouched file-backed streams straight from the source without loading them into memory.
                    int rawLen = st.RawLength;
                    var sdict = st.Dict;
                    if (sdict["Length"] is not PdfNum sln || (int)Math.Round(sln.Value) != rawLen)
                    {
                        sdict = new PdfDict();
                        foreach (var kv in st.Dict.Items) sdict.Items[kv.Key] = kv.Value;
                        sdict["Length"] = new PdfNum(rawLen);
                    }
                    WriteObject(s, sdict, null, objNum, gen);
                    W("\nstream\n");
                    st.CopyRawTo(s);
                    W("\nendstream");
                    break;
                }
                var raw = st.ReadRawUncached();
                if (enc is not null && objNum != enc.EncryptObjectNumber) raw = enc.Encrypt(objNum, gen, true, raw);
                // /Length must always describe the bytes actually written (encryption and new streams change it).
                var sd = st.Dict;
                if (sd["Length"] is not PdfNum ln || (int)Math.Round(ln.Value) != raw.Length)
                {
                    sd = new PdfDict();
                    foreach (var kv in st.Dict.Items) sd.Items[kv.Key] = kv.Value;
                    sd["Length"] = new PdfNum(raw.Length);
                }
                WriteObject(s, sd, enc, objNum, gen);
                W("\nstream\n");
                s.Write(raw, 0, raw.Length);
                W("\nendstream"); break;
            default: W("null"); break;
        }
    }

    public static string EscapeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
        {
            if (c < 33 || c > 126 || c is '#' or '/' or '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '%')
                sb.Append('#').Append(((int)c & 0xFF).ToString("X2"));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static void WriteString(Stream s, byte[] bytes, bool hex)
    {
        bool binary = hex || bytes.Any(b => b < 32 && b is not (9 or 10 or 13) || b > 126);
        if (binary)
        {
            var sb = new StringBuilder("<");
            foreach (var b in bytes) sb.Append(b.ToString("X2"));
            sb.Append('>');
            var hb = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(hb, 0, hb.Length);
        }
        else
        {
            var ms = new MemoryStream();
            ms.WriteByte((byte)'(');
            foreach (var b in bytes)
            {
                if (b is (byte)'(' or (byte)')' or (byte)'\\') ms.WriteByte((byte)'\\');
                ms.WriteByte(b);
            }
            ms.WriteByte((byte)')');
            var arr = ms.ToArray(); s.Write(arr, 0, arr.Length);
        }
    }
}

/// <summary>Appends an incremental update to an existing PDF (used for digital signatures and annotation-only changes).</summary>
public static class PdfIncremental
{
    public sealed class Update
    {
        public byte[] Base { get; init; } = Array.Empty<byte>();
        public SortedDictionary<int, PdfObj> Objects { get; } = new();
        public Dictionary<string, PdfObj> TrailerUpdates { get; } = new(StringComparer.Ordinal);
        public int PrevXref { get; init; }
        public int Size { get; set; }
    }

    /// <summary>Builds the incremental update bytes with a /ByteRange placeholder token «BYTERANGE» that the caller may replace with a fixed-width value.</summary>
    public static byte[] Build(Update update, int existingSize, Func<long, long, long, byte[], byte[]>? byteRangePlaceholder = null)
    {
        var ms = new MemoryStream();
        ms.Write(update.Base, 0, update.Base.Length);
        if (ms.Length > 0)
        {
            var last = update.Base[^1];
            if (last != 10 && last != 13) ms.WriteByte(10);
        }
        var offsets = new Dictionary<int, long>();
        var enc = update.Objects;
        int size = Math.Max(existingSize, (enc.Keys.Count > 0 ? enc.Keys.Max() : 0) + 1);
        foreach (var kv in enc)
        {
            offsets[kv.Key] = ms.Position;
            var head = Encoding.ASCII.GetBytes($"{kv.Key} 0 obj\n");
            ms.Write(head, 0, head.Length);
            PdfWriter.WriteObject(ms, kv.Value, null, kv.Key, 0);
            var tail = Encoding.ASCII.GetBytes("\nendobj\n");
            ms.Write(tail, 0, tail.Length);
        }
        long xref = ms.Position;
        var sb = new StringBuilder();
        sb.Append("xref\n");
        // One subsection per contiguous run is valid; a single 0..size table is simplest.
        sb.Append($"0 {size}\n");
        sb.Append("0000000000 65535 f \n");
        for (int i = 1; i < size; i++)
            sb.Append(offsets.TryGetValue(i, out var o) ? $"{o:0000000000} 00000 n \n" : "0000000000 65535 f \n");
        var trailer = new PdfDict();
        foreach (var kv in update.TrailerUpdates) trailer[kv.Key] = kv.Value;
        trailer["Size"] = new PdfNum(size);
        trailer["Prev"] = new PdfNum(update.PrevXref);
        sb.Append("trailer\n");
        var tms = new MemoryStream();
        PdfWriter.WriteObject(tms, trailer, null, 0, 0);
        sb.Append(Encoding.Latin1.GetString(tms.ToArray()));
        sb.Append($"\nstartxref\n{xref}\n%%EOF\n");
        var tb = Encoding.Latin1.GetBytes(sb.ToString());
        ms.Write(tb, 0, tb.Length);
        return ms.ToArray();
    }
}
