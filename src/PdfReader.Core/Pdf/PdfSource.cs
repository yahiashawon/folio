using System.Text;

namespace PdfReader.Core.Pdf;

/// <summary>
/// Read-only random-access view over a PDF file or memory buffer. File-backed sources read 64 KB pages on
/// demand and keep only a small page cache, so opening a very large PDF does not copy the whole file into memory.
/// The file is opened with ReadWrite/Delete sharing, so other readers, writers and the save pipeline are never
/// blocked by an open parser.
/// </summary>
internal sealed class PdfSource : IDisposable
{
    private const int PageSize = 1 << 16;
    private const int PageShift = 16;
    private const int CacheSlots = 16;

    private readonly byte[]? _bytes;
    private readonly FileStream? _file;
    private readonly byte[]?[] _pages = new byte[]?[CacheSlots];
    private readonly int[] _pageNos = new int[CacheSlots];
    private readonly object _gate = new();
    private int _clock;
    private byte[]? _lastPage;
    private int _lastPageNo = -1;

    public int Length { get; }
    public bool IsFile => _file is not null;

    private PdfSource(byte[] bytes)
    {
        _bytes = bytes;
        Length = bytes.Length;
    }

    private PdfSource(FileStream file)
    {
        _file = file;
        Length = checked((int)file.Length);
    }

    public static PdfSource FromBytes(byte[] data) => new(data);

    public static PdfSource Open(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > int.MaxValue)
            throw new PdfException("This PDF is larger than 2 GB. PDFs above the 2 GB addressable limit are not supported yet.");
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
        try { return new PdfSource(fs); }
        catch { fs.Dispose(); throw; }
    }

    public byte this[int index]
    {
        get
        {
            if (_bytes is not null) return _bytes[index];
            int pageNo = index >> PageShift;
            var page = _lastPage;
            if (page is null || _lastPageNo != pageNo) page = LoadPage(pageNo);
            return page![index & (PageSize - 1)];
        }
    }

    private byte[] LoadPage(int pageNo)
    {
        lock (_gate)
        {
            if (_lastPage is not null && _lastPageNo == pageNo) return _lastPage;
            for (int i = 0; i < CacheSlots; i++)
            {
                if (_pageNos[i] == pageNo && _pages[i] is { } cached)
                {
                    _lastPage = cached;
                    _lastPageNo = pageNo;
                    return cached;
                }
            }
            int slot = _clock;
            _clock = (_clock + 1) % CacheSlots;
            var buf = _pages[slot] ?? new byte[PageSize];
            long start = (long)pageNo << PageShift;
            int want = (int)Math.Min(PageSize, Length - start);
            int got = 0;
            while (got < want)
            {
                int n = RandomAccess.Read(_file!.SafeFileHandle, buf.AsSpan(got, want - got), start + got);
                if (n <= 0) break;
                got += n;
            }
            _pages[slot] = buf;
            _pageNos[slot] = pageNo;
            _lastPage = buf;
            _lastPageNo = pageNo;
            return buf;
        }
    }

    public byte[] ReadBytes(int offset, int count)
    {
        if (count <= 0) return Array.Empty<byte>();
        if (offset < 0 || offset > Length - count) throw new PdfException("Unexpected end of PDF data.");
        if (_bytes is not null) return _bytes.AsSpan(offset, count).ToArray();
        var result = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = RandomAccess.Read(_file!.SafeFileHandle, result.AsSpan(got, count - got), (long)offset + got);
            if (n <= 0) break;
            got += n;
        }
        return got == count ? result : result.AsSpan(0, got).ToArray();
    }

    public string Ascii(int offset, int count) => Encoding.ASCII.GetString(ReadBytes(offset, count));

    /// <summary>Streams a byte range straight from the source file to the output without materialising it.</summary>
    public void CopyTo(Stream output, int offset, int count)
    {
        if (count <= 0) return;
        if (offset < 0 || offset > Length - count) throw new PdfException("Unexpected end of PDF data.");
        if (_bytes is not null) { output.Write(_bytes, offset, count); return; }
        var buffer = new byte[256 * 1024];
        int remaining = count;
        long pos = offset;
        while (remaining > 0)
        {
            int want = Math.Min(buffer.Length, remaining);
            int n = RandomAccess.Read(_file!.SafeFileHandle, buffer.AsSpan(0, want), pos);
            if (n <= 0) throw new PdfException("Unexpected end of PDF data while copying a stream.");
            output.Write(buffer, 0, n);
            pos += n;
            remaining -= n;
        }
    }

    public int IndexOf(string needle, int start)
    {
        var bytes = Encoding.ASCII.GetBytes(needle);
        if (bytes.Length == 0) return Math.Max(0, start);
        int n = bytes.Length;
        int i = Math.Max(0, start);
        while (i <= Length - n)
        {
            var chunk = ReadBytes(i, Math.Min(64 * 1024 + n, Length - i));
            for (int k = 0; k <= chunk.Length - n; k++)
            {
                bool ok = true;
                for (int j = 0; j < n; j++)
                {
                    if (chunk[k + j] != bytes[j]) { ok = false; break; }
                }
                if (ok) return i + k;
            }
            i += chunk.Length - n + 1;
            if (chunk.Length < n) break;
        }
        return -1;
    }

    /// <summary>Reads up to <paramref name="buffer"/>.Length bytes starting at <paramref name="offset"/>.</summary>
    internal int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= Length || buffer.Length == 0) return 0;
        int want = (int)Math.Min(buffer.Length, Length - offset);
        if (_bytes is not null)
        {
            _bytes.AsSpan((int)offset, want).CopyTo(buffer);
            return want;
        }
        int got = 0;
        while (got < want)
        {
            int n = RandomAccess.Read(_file!.SafeFileHandle, buffer.Slice(got, want - got), offset + got);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    public bool IsWhitespaceToEnd(long from)
    {
        var buf = new byte[64 * 1024];
        long pos = Math.Max(0, from);
        while (pos < Length)
        {
            int n = Read(pos, buf);
            if (n <= 0) return false;
            for (int i = 0; i < n; i++)
                if (buf[i] is not ((byte)9 or (byte)10 or (byte)13 or (byte)32)) return false;
            pos += n;
        }
        return true;
    }

    ~PdfSource() { try { _file?.Dispose(); } catch { } }

    public void Dispose()
    {
        _file?.Dispose();
        GC.SuppressFinalize(this);
    }
}
