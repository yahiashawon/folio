using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace PdfReader.Core.Pdf;

/// <summary>One entry returned by a WebDAV PROPFIND listing.</summary>
public sealed class WebDavEntry
{
    public string Name { get; init; } = "";
    public string Href { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsCollection { get; init; }
    public long Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public override string ToString() => Name;
}

/// <summary>Small WebDAV (RFC 4918) client: PROPFIND listing, GET/PUT transfers, MKCOL and DELETE, optional Basic auth.</summary>
public sealed class WebDavClient : IDisposable
{
    private static readonly XNamespace D = "DAV:";
    private readonly HttpClient _http;
    private readonly string _baseUri;

    public WebDavClient(string baseUri, string? userName = null, string? password = null, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(baseUri)) throw new PdfException("A WebDAV server URL is required.");
        _baseUri = NormalizeBase(baseUri);
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        _http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Folio/2.0 (WebDAV)");
        if (!string.IsNullOrEmpty(userName))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(userName + ":" + (password ?? "")));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
    }

    public string BaseUri => _baseUri;

    private static string NormalizeBase(string uri)
    {
        uri = uri.Trim();
        if (!uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            uri = "https://" + uri;
        if (!uri.EndsWith('/')) uri += "/";
        return uri;
    }

    /// <summary>Builds a request URI for a path relative to the configured base (segments are percent-encoded).</summary>
    public Uri Resolve(string relativePath)
    {
        relativePath = (relativePath ?? "").Replace('\\', '/').TrimStart('/');
        var baseUri = new Uri(_baseUri);
        var target = new Uri(baseUri, string.Join("/", relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString)));
        return target;
    }

    private static string UnescapePath(string path) => Uri.UnescapeDataString(path ?? "");

    public async Task<IReadOnlyList<WebDavEntry>> ListAsync(string remoteDir = "", CancellationToken ct = default)
    {
        // PROPFIND Depth: 1 with a small propfind body (allprop is not supported by every server).
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), Resolve(remoteDir));
        req.Headers.TryAddWithoutValidation("Depth", "1");
        req.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop>" +
            "<d:resourcetype/><d:getcontentlength/><d:getlastmodified/><d:displayname/></d:prop></d:propfind>",
            Encoding.UTF8, "application/xml");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new PdfException("WebDAV sign-in failed: check the user name and password.");
        if (resp.StatusCode == HttpStatusCode.NotFound) throw new PdfException("The WebDAV folder does not exist on the server.");
        if ((int)resp.StatusCode != 207 && (int)resp.StatusCode != 200 && !resp.IsSuccessStatusCode)
            throw new PdfException($"WebDAV PROPFIND failed ({(int)resp.StatusCode} {resp.ReasonPhrase}).");
        string xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var self = Resolve(remoteDir).AbsolutePath.TrimEnd('/');
        return ParseMultiStatus(xml, self);
    }

    internal static List<WebDavEntry> ParseMultiStatus(string xml, string? selfPath = null)
    {
        var list = new List<WebDavEntry>();
        var doc = XDocument.Parse(xml);
        foreach (var resp in doc.Descendants(D + "response"))
        {
            string href = (string?)resp.Element(D + "href") ?? "";
            if (href.Length == 0) continue;
            string path = href;
            if (Uri.TryCreate(href, UriKind.Absolute, out var abs)) path = abs.AbsolutePath;
            string decoded = UnescapePath(path);
            string name = decoded.TrimEnd('/').Split('/').LastOrDefault() ?? "";
            // Use status 200 propstat when available.
            var prop = resp.Elements(D + "propstat")
                .Where(ps => ((string?)ps.Element(D + "status") ?? "").Contains(" 200"))
                .Select(ps => ps.Element(D + "prop")).FirstOrDefault(p => p is not null) ?? resp.Element(D + "prop");
            bool isDir = prop?.Element(D + "resourcetype")?.Element(D + "collection") is not null;
            long size = 0;
            if (prop?.Element(D + "getcontentlength")?.Value is { Length: > 0 } len) long.TryParse(len.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
            DateTimeOffset? modified = null;
            if (prop?.Element(D + "getlastmodified")?.Value is { Length: > 0 } mod)
            {
                if (DateTimeOffset.TryParse(mod, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)) modified = dt;
            }
            if (prop?.Element(D + "displayname")?.Value is { Length: > 0 } dn && name.Length == 0) name = dn;
            // The first response is the requested collection itself: skip it so listings only contain children.
            if (selfPath is not null && isDir && string.Equals(href.TrimEnd('/'), selfPath, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new WebDavEntry { Name = name, Href = href, Path = decoded, IsCollection = isDir, Size = size, Modified = modified });
        }
        return list.OrderByDescending(e => e.IsCollection).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, Resolve(remotePath));
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new PdfException("WebDAV request failed: " + ex.Message, 0, ex); }
    }

    /// <summary>Uploads a local file to the remote path, creating intermediate collections when needed.</summary>
    public async Task UploadAsync(string remotePath, string localPath, CancellationToken ct = default)
    {
        if (!File.Exists(localPath)) throw new PdfException("The local file to upload does not exist.");
        remotePath = (remotePath ?? "").Replace('\\', '/').TrimStart('/');
        int slash = remotePath.LastIndexOf('/');
        if (slash > 0) await EnsureCollectionAsync(remotePath[..slash], ct).ConfigureAwait(false);
        byte[] bytes = await File.ReadAllBytesAsync(localPath, ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Put, Resolve(remotePath));
        req.Content = new ByteArrayContent(bytes);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new PdfException($"WebDAV upload failed ({(int)resp.StatusCode} {resp.ReasonPhrase}).");
    }

    public async Task DownloadAsync(string remotePath, string localPath, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Resolve(remotePath));
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) throw new PdfException("The file was not found on the WebDAV server.");
        if (!resp.IsSuccessStatusCode) throw new PdfException($"WebDAV download failed ({(int)resp.StatusCode} {resp.ReasonPhrase}).");
        string? dir = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = localPath + ".dav-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await stream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }
            File.Move(temp, localPath, true);
        }
        finally { if (File.Exists(temp)) try { File.Delete(temp); } catch { } }
    }

    /// <summary>Creates a collection (and missing parents) with MKCOL. Existing collections are left untouched.</summary>
    public async Task EnsureCollectionAsync(string remoteDir, CancellationToken ct = default)
    {
        var segments = (remoteDir ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "";
        foreach (var seg in segments)
        {
            current = current.Length == 0 ? seg : current + "/" + seg;
            using var req = new HttpRequestMessage(new HttpMethod("MKCOL"), Resolve(current));
            using var resp = await SendAsync(req, ct).ConfigureAwait(false);
            // 201 Created, 405 Method Not Allowed (already exists) and 301/302 redirects are all acceptable here.
            if (resp.IsSuccessStatusCode || resp.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.Conflict) continue;
            if ((int)resp.StatusCode is 405 or 301 or 302 or 409) continue;
            throw new PdfException($"WebDAV could not create the folder '{seg}' ({(int)resp.StatusCode} {resp.ReasonPhrase}).");
        }
    }

    public async Task DeleteAsync(string remotePath, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, Resolve(remotePath));
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return;
        if (!resp.IsSuccessStatusCode) throw new PdfException($"WebDAV delete failed ({(int)resp.StatusCode} {resp.ReasonPhrase}).");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        try { return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new PdfException("The WebDAV server did not respond in time."); }
        catch (HttpRequestException ex) { throw new PdfException("WebDAV request failed: " + ex.Message, 0, ex); }
    }

    public void Dispose() => _http.Dispose();
}
