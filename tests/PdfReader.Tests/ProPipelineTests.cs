using System.Net;
using System.Net.Sockets;
using System.Text;
using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>Exercises the save-transform pipeline of the engine and the WebDAV client against a loopback test server.</summary>
public class ProPipelineTests
{
    // ------------------------------------------------------------------ save transform pipeline

    [Fact]
    public async Task SaveTransform_EncryptThenDecrypt_KeepsSessionUsable()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.CopyFixture("brochure.pdf", "pro-pipe-src.pdf");
        var info = await engine.OpenAsync(src);
        try
        {
            string enc = ProTestKit.Work("pro-pipe-enc.pdf");
            var options = SecurityOptions.ReadOnlyCopy;
            options.UserPassword = "pipe-user";
            options.OwnerPassword = "pipe-owner";
            await engine.SaveAsync(info.Id, enc, temp =>
            {
                string output = temp + ".enc.pdf";
                PdfSecurity.Apply(temp, output, null, options);
                return output;
            }, "pipe-user", clearPassword: false);

            Assert.True(PdfSecurity.IsEncrypted(enc));
            var encryptedText = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Folio", encryptedText.Text);

            string dec = ProTestKit.Work("pro-pipe-dec.pdf");
            await engine.SaveAsync(info.Id, dec, temp =>
            {
                string output = temp + ".dec.pdf";
                PdfSecurity.Apply(temp, output, "pipe-user", null);
                return output;
            }, null, clearPassword: true);

            Assert.False(PdfSecurity.IsEncrypted(dec));
            var plainText = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Folio", plainText.Text);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task SaveTransform_RedactionOutputReplacesInMemoryDocument()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.CopyFixture("brochure.pdf", "pro-pipe-redact-src.pdf");
        var info = await engine.OpenAsync(src);
        try
        {
            var line = ContentEditor.ListTextLines(PdfFile.Load(src), 0).First(l => l.Text.Contains("Documents"));
            string target = ProTestKit.Work("pro-pipe-redact.pdf");
            await engine.SaveAsync(info.Id, target, temp =>
            {
                string output = temp + ".red.pdf";
                ContentEditor.ApplyRedactions(temp, output, new Dictionary<int, List<PdfRect>> { [0] = new() { line.Rect.Inflate(1) } });
                return output;
            }, null, false);

            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.DoesNotContain("Documents, beautifully read", text.Text);
            Assert.Contains("Folio", text.Text);
            var rendered = await engine.RenderPageAsync(info.Id, 0, 0.4, false);
            Assert.True(rendered.Length > 1000);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    // ------------------------------------------------------------------ WebDAV over a loopback server

    [Fact]
    public async Task WebDav_UploadListDownloadDelete_RoundTrips()
    {
        using var server = new MiniDavServer("alice", "s3cret");
        string local = ProTestKit.Work("pro-dav-upload.pdf");
        PdfWriter.WriteFull(PdfFile.Load(ProTestKit.Brochure), local);
        byte[] original = File.ReadAllBytes(local);

        using var client = new WebDavClient(server.BaseUri, "alice", "s3cret");
        await client.UploadAsync("docs/report.pdf", local);

        var listed = await client.ListAsync("docs");
        var entry = Assert.Single(listed);
        Assert.Equal("report.pdf", entry.Name);
        Assert.False(entry.IsCollection);
        Assert.Equal(original.Length, entry.Size);

        Assert.True(await client.ExistsAsync("docs/report.pdf"));
        Assert.False(await client.ExistsAsync("docs/missing.pdf"));

        string downloaded = ProTestKit.Work("pro-dav-downloaded.pdf");
        await client.DownloadAsync("docs/report.pdf", downloaded);
        Assert.Equal(original, File.ReadAllBytes(downloaded));

        await client.DeleteAsync("docs/report.pdf");
        Assert.False(await client.ExistsAsync("docs/report.pdf"));
        Assert.Empty(await client.ListAsync("docs"));

        // Upload at the root does not need MKCOL.
        await client.UploadAsync("top.pdf", local);
        Assert.True(await client.ExistsAsync("top.pdf"));
        Assert.Equal(1, server.MkcolCount);
        Assert.Contains("PROPFIND", server.Methods);
        Assert.Contains("PUT", server.Methods);
        Assert.Contains("DELETE", server.Methods);
        Assert.Contains("HEAD", server.Methods);
    }

    [Fact]
    public async Task WebDav_WrongPasswordAndMissingFile_ReportFriendlyErrors()
    {
        using var server = new MiniDavServer("alice", "s3cret");
        using var bad = new WebDavClient(server.BaseUri, "alice", "wrong");
        var ex = await Assert.ThrowsAsync<PdfException>(() => bad.ListAsync(""));
        Assert.Contains("sign-in failed", ex.Message, StringComparison.OrdinalIgnoreCase);

        using var good = new WebDavClient(server.BaseUri, "alice", "s3cret");
        await Assert.ThrowsAsync<PdfException>(() => good.DownloadAsync("nope.pdf", ProTestKit.Work("pro-dav-missing.pdf")));
    }

    /// <summary>Tiny in-memory WebDAV subset (PROPFIND depth 1, MKCOL, PUT, GET, HEAD, DELETE) on a loopback TCP socket.</summary>
    private sealed class MiniDavServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string? _user;
        private readonly string? _password;
        private readonly HashSet<string> _dirs = new(StringComparer.Ordinal) { "/dav" };
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        public string BaseUri { get; }
        public List<string> Methods { get; } = new();
        public int MkcolCount { get; private set; }

        public MiniDavServer(string? user = null, string? password = null)
        {
            _user = user;
            _password = password;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            BaseUri = $"http://127.0.0.1:{port}/dav/";
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    byte[]? headBytes = await ReadHeadAsync(stream);
                    if (headBytes is null) return;
                    string head = Encoding.Latin1.GetString(headBytes);
                    var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    var requestLine = lines[0].Split(' ');
                    string method = requestLine[0];
                    string target = Uri.UnescapeDataString(requestLine[1].Split('?')[0]);
                    string path = target.Length > 1 ? target.TrimEnd('/') : target;
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
                    }
                    byte[] body = Array.Empty<byte>();
                    if (headers.TryGetValue("Content-Length", out var lenText) && int.TryParse(lenText, out int len) && len > 0)
                    {
                        body = new byte[len];
                        int read = 0;
                        while (read < len)
                        {
                            int n = await stream.ReadAsync(body.AsMemory(read, len - read));
                            if (n <= 0) break;
                            read += n;
                        }
                    }

                    lock (_gate) Methods.Add(method);

                    if (_user is not null)
                    {
                        string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_user + ":" + (_password ?? "")));
                        if (!headers.TryGetValue("Authorization", out var auth) || auth != expected)
                        {
                            await WriteResponseAsync(stream, 401, "Unauthorized", Array.Empty<byte>(), "WWW-Authenticate: Basic realm=\"FolioTest\"\r\n");
                            return;
                        }
                    }

                    (int status, string reason, byte[] payload, string extra) = Dispatch(method, path, headers, body);
                    await WriteResponseAsync(stream, status, reason, payload, extra);
                }
                catch { }
            }
        }

        private (int, string, byte[], string) Dispatch(string method, string path, Dictionary<string, string> headers, byte[] body)
        {
            lock (_gate)
            {
                switch (method)
                {
                    case "PROPFIND":
                    {
                        if (!_dirs.Contains(path)) return (404, "Not Found", Array.Empty<byte>(), "");
                        var sb = new StringBuilder();
                        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><d:multistatus xmlns:d=\"DAV:\">");
                        sb.Append($"<d:response><d:href>{path}/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                        bool depthOne = !headers.TryGetValue("Depth", out var depth) || depth != "0";
                        if (depthOne)
                        {
                            foreach (var d in _dirs.Where(d => d != path && Parent(d) == path).OrderBy(d => d, StringComparer.Ordinal))
                                sb.Append($"<d:response><d:href>{d}/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                            foreach (var f in _files.Where(f => Parent(f.Key) == path).OrderBy(f => f.Key, StringComparer.Ordinal))
                                sb.Append($"<d:response><d:href>{f.Key}</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>{f.Value.Length}</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                        }
                        sb.Append("</d:multistatus>");
                        return (207, "Multi-Status", Encoding.UTF8.GetBytes(sb.ToString()), "Content-Type: application/xml; charset=utf-8\r\n");
                    }
                    case "MKCOL":
                        MkcolCount++;
                        if (_dirs.Contains(path) || _files.ContainsKey(path)) return (405, "Method Not Allowed", Array.Empty<byte>(), "");
                        _dirs.Add(path);
                        return (201, "Created", Array.Empty<byte>(), "");
                    case "PUT":
                        if (!_dirs.Contains(Parent(path))) return (409, "Conflict", Array.Empty<byte>(), "");
                        _files[path] = body;
                        return (201, "Created", Array.Empty<byte>(), "");
                    case "GET":
                        return _files.TryGetValue(path, out var data) ? (200, "OK", data, "Content-Type: application/pdf\r\n") : (404, "Not Found", Array.Empty<byte>(), "");
                    case "HEAD":
                        return _files.TryGetValue(path, out var headData) ? (200, "OK", Array.Empty<byte>(), $"Content-Length: {headData.Length}\r\n") : (404, "Not Found", Array.Empty<byte>(), "");
                    case "DELETE":
                        if (_files.Remove(path)) return (204, "No Content", Array.Empty<byte>(), "");
                        return (404, "Not Found", Array.Empty<byte>(), "");
                    default:
                        return (405, "Method Not Allowed", Array.Empty<byte>(), "");
                }
            }
        }

        private static string Parent(string path)
        {
            int i = path.LastIndexOf('/');
            return i <= 0 ? "" : path[..i];
        }

        private static async Task<byte[]?> ReadHeadAsync(Stream stream)
        {
            var ms = new MemoryStream();
            var one = new byte[1];
            while (true)
            {
                int n = await stream.ReadAsync(one.AsMemory(0, 1));
                if (n <= 0) return ms.Length == 0 ? null : ms.ToArray();
                ms.WriteByte(one[0]);
                int len = (int)ms.Length;
                if (len >= 4)
                {
                    var arr = ms.GetBuffer();
                    if (arr[len - 4] == '\r' && arr[len - 3] == '\n' && arr[len - 2] == '\r' && arr[len - 1] == '\n')
                        return ms.ToArray();
                }
            }
        }

        private static async Task WriteResponseAsync(Stream stream, int status, string reason, byte[] body, string extraHeaders)
        {
            string lengthHeader = extraHeaders.Contains("Content-Length:", StringComparison.OrdinalIgnoreCase) ? "" : $"Content-Length: {body.Length}\r\n";
            string head = $"HTTP/1.1 {status} {reason}\r\n{lengthHeader}Connection: close\r\n{extraHeaders}\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes);
            if (body.Length > 0) await stream.WriteAsync(body);
            await stream.FlushAsync();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }
}
