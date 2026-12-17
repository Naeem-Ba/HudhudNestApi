using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HudhudNestApi.Application.Common.Images;

namespace HudhudNestApi.Infrastructure.Tests.Media.Fakes;

/// <summary>
/// A local stand-in of the image provider, so the upload, delete and backfill code can be tested in CI without a network or
/// credentials: the real Cloudinary SDK talks to this listener (through <c>ApiBaseAddress</c>) and the real delivery service
/// signs URLs; <see cref="Delivery"/> answers the plain HTTP fetches (downloads and the 200/401 verification). It models only
/// what the code under test relies on: upload (multipart) with the existing-asset answer, destroy, the specific-resources
/// listing, and the delivery rules (a signed derivative opens, the unsigned authenticated original does not).
/// </summary>
internal sealed class FakeCloudinaryProvider : IDisposable
{
    public const string Cloud = "fake-cloud";

    private readonly HttpListener _listener = new();
    private readonly object _gate = new();
    private int _uploads;

    public FakeCloudinaryProvider()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        BaseAddress = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(BaseAddress + "/");
        _listener.Start();
        _ = Task.Run(Loop);
        Delivery = new FakeDeliveryHandler(this);
    }

    public string BaseAddress { get; }
    public FakeDeliveryHandler Delivery { get; }

    /// <summary>(type, public id) to bytes.</summary>
    public Dictionary<(string Type, string Id), byte[]> Assets { get; } = new();
    public List<string> Calls { get; } = new();
    public List<Dictionary<string, string>> UploadFields { get; } = new();

    /// <summary>Decides the answer of the n-th upload (1-based): null = normal, otherwise an HTTP status and the error text.</summary>
    public Func<int, (int Status, string Message)?>? UploadBehavior { get; set; }
    /// <summary>Runs after an upload stored its asset (type, id): lets a test change the world mid-run.</summary>
    public Action<string, string>? AfterUpload { get; set; }
    public bool DestroyAnswersError { get; set; }
    /// <summary>Makes the secure_url of authenticated uploads carry a signature shape the stripper does not know.</summary>
    public bool OddSignature { get; set; }

    public void AddPublic(string id, byte[] bytes) => Assets[("upload", id)] = bytes;
    public string PublicUrl(string id) => $"https://res.cloudinary.com/{Cloud}/image/upload/v1700000000/{id}.jpg";

    public void Dispose()
    {
        try { _listener.Close(); } catch { /* already closed */ }
    }

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            try { Handle(ctx); }
            catch (Exception ex) { Write(ctx, 500, new { error = new { message = "fake provider failure: " + ex.GetType().Name } }); }
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (ctx.Request.HttpMethod == "POST" && path.EndsWith("/image/upload", StringComparison.Ordinal)) { Upload(ctx); return; }
        if (ctx.Request.HttpMethod == "POST" && path.EndsWith("/image/destroy", StringComparison.Ordinal)) { Destroy(ctx); return; }
        if (ctx.Request.HttpMethod == "GET" && (path.EndsWith("/resources/image", StringComparison.Ordinal) || path.Contains("/resources/image/", StringComparison.Ordinal))) { Resources(ctx); return; }
        Write(ctx, 404, new { error = new { message = "unknown route " + path } });
    }

    private void Upload(HttpListenerContext ctx)
    {
        var (fields, file) = ReadMultipart(ctx);
        var n = Interlocked.Increment(ref _uploads);
        var type = fields.GetValueOrDefault("type") ?? "upload";
        var id = fields.GetValueOrDefault("public_id") ?? $"generated/{Guid.NewGuid():N}";
        if (fields.TryGetValue("folder", out var folder) && !id.StartsWith(folder + "/", StringComparison.Ordinal)) id = $"{folder}/{Guid.NewGuid():N}";
        lock (_gate) { Calls.Add($"upload:{type}:{id}"); UploadFields.Add(fields); }

        var behavior = UploadBehavior?.Invoke(n);
        if (behavior is { } b) { Write(ctx, b.Status, new { error = new { message = b.Message } }); return; }

        bool existing;
        byte[] bytes;
        lock (_gate)
        {
            existing = Assets.TryGetValue((type, id), out var present);
            bytes = existing ? present! : file;
            if (!existing) Assets[(type, id)] = bytes;
        }
        AfterUpload?.Invoke(type, id);   // before the answer, so a test can change the world deterministically between upload and database update
        var size = ImageHeaderReader.TryRead(new MemoryStream(bytes), "image/jpeg") ?? ImageHeaderReader.TryRead(new MemoryStream(bytes), "image/png") ?? (0, 0);
        var sig = type == "authenticated" ? (OddSignature ? "s--ab.cd--/" : "s--Ab12Cd34--/") : "";
        Write(ctx, 200, new Dictionary<string, object?>
        {
            ["public_id"] = id,
            ["version"] = 1700000000,
            ["signature"] = "x",
            ["width"] = size.Item1,
            ["height"] = size.Item2,
            ["format"] = "jpg",
            ["resource_type"] = "image",
            ["created_at"] = "2026-12-17T00:00:00Z",
            ["bytes"] = bytes.Length,
            ["type"] = type,
            ["etag"] = "e",
            ["url"] = $"http://res.cloudinary.com/{Cloud}/image/{type}/{sig}v1700000000/{id}.jpg",
            ["secure_url"] = $"https://res.cloudinary.com/{Cloud}/image/{type}/{sig}v1700000000/{id}.jpg",
            ["existing"] = existing,
        });
    }

    private void Destroy(HttpListenerContext ctx)
    {
        Dictionary<string, string> form;
        if ((ctx.Request.ContentType ?? "").StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)) form = ReadMultipart(ctx).Fields;
        else
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var parsed = System.Web.HttpUtility.ParseQueryString(reader.ReadToEnd());
            form = parsed.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => parsed[k] ?? "");
        }
        var type = form.GetValueOrDefault("type") ?? "upload"; var id = form.GetValueOrDefault("public_id") ?? "";
        lock (_gate) Calls.Add($"destroy:{type}:{id}");
        if (DestroyAnswersError) { Write(ctx, 500, new { error = new { message = "destroy refused" } }); return; }
        bool removed;
        lock (_gate) removed = Assets.Remove((type, id));
        Write(ctx, 200, new { result = removed ? "ok" : "not found" });
    }

    private void Resources(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        var last = path[(path.LastIndexOf('/') + 1)..];
        var type = last == "image" ? ctx.Request.QueryString["type"] ?? "upload" : last;   // the SDK sends the type either in the path or as a parameter
        var ids = new List<string>();
        foreach (var key in ctx.Request.QueryString.AllKeys)
            if (key is not null && key.StartsWith("public_ids", StringComparison.Ordinal)) ids.AddRange(ctx.Request.QueryString.GetValues(key) ?? []);
        lock (_gate) Calls.Add($"list:{type}:{ids.Count}");
        var found = ids.Where(i => Assets.ContainsKey((type, i))).Select(i => new Dictionary<string, object?> { ["public_id"] = i, ["type"] = type, ["resource_type"] = "image" }).ToList();
        Write(ctx, 200, new { resources = found });
    }

    private static (Dictionary<string, string> Fields, byte[] File) ReadMultipart(HttpListenerContext ctx)
    {
        using var ms = new MemoryStream();
        ctx.Request.InputStream.CopyTo(ms);
        var body = ms.ToArray();
        var boundary = Regex.Match(ctx.Request.ContentType ?? "", "boundary=\"?([^\";]+)\"?").Groups[1].Value;
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var fields = new Dictionary<string, string>();
        var file = Array.Empty<byte>();
        var positions = new List<int>();
        for (var i = 0; i <= body.Length - delimiter.Length; i++)
            if (body.AsSpan(i, delimiter.Length).SequenceEqual(delimiter)) { positions.Add(i); i += delimiter.Length - 1; }
        for (var p = 0; p < positions.Count - 1; p++)
        {
            var start = positions[p] + delimiter.Length + 2;            // after the boundary line's CRLF
            var end = positions[p + 1] - 2;                              // before the CRLF that precedes the next boundary
            if (end <= start) continue;
            var part = body.AsSpan(start, end - start);
            var split = part.IndexOf("\r\n\r\n"u8);
            if (split < 0) continue;
            var headers = Encoding.UTF8.GetString(part[..split]);
            var content = part[(split + 4)..];
            var name = Regex.Match(headers, "[\\s;]name=\"?([^\";\\r\\n]+)\"?").Groups[1].Value;
            if (name == "file") file = content.ToArray();
            else fields[name] = Encoding.UTF8.GetString(content);
        }
        return (fields, file);
    }

    private static void Write(HttpListenerContext ctx, int status, object payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    /// <summary>The plain HTTP side: what a browser or the backfill gets from res.cloudinary.com.</summary>
    internal sealed class FakeDeliveryHandler(FakeCloudinaryProvider owner) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        /// <summary>Status for a signed derivative instead of the real answer (null = real).</summary>
        public HttpStatusCode? SignedDerivativeStatus { get; set; }
        /// <summary>Status for the unsigned authenticated original instead of 401 (null = 401).</summary>
        public HttpStatusCode? UnsignedOriginalStatus { get; set; }
        /// <summary>Status for the download of a public original instead of the real answer (null = real).</summary>
        public Func<int, HttpStatusCode?>? DownloadStatus { get; set; }
        /// <summary>Declared Content-Length of a public download (to model a huge file).</summary>
        public long? DeclaredLength { get; set; }
        public bool VerificationThrows { get; set; }
        private int _downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (owner._gate) Requests.Add(url);
            var path = request.RequestUri.AbsolutePath;

            var pub = Regex.Match(path, @"^/[^/]+/image/upload/v\d+/(?<id>.+)\.\w+$");
            if (pub.Success)
            {
                var n = Interlocked.Increment(ref _downloads);
                if (DownloadStatus?.Invoke(n) is { } forced) return Task.FromResult(new HttpResponseMessage(forced));
                if (!owner.Assets.TryGetValue(("upload", Uri.UnescapeDataString(pub.Groups["id"].Value)), out var bytes)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                ok.Content.Headers.ContentType = new("image/jpeg");
                if (DeclaredLength is { } len) ok.Content.Headers.ContentLength = len;
                return Task.FromResult(ok);
            }

            if (VerificationThrows) throw new HttpRequestException("network down");

            var auth = Regex.Match(path, @"^/[^/]+/image/authenticated/(?<rest>.+)$");
            if (auth.Success)
            {
                var rest = auth.Groups["rest"].Value;
                var signedDerivative = rest.StartsWith("s--", StringComparison.Ordinal) && rest.Contains("/t_wm_", StringComparison.Ordinal);
                if (!signedDerivative)
                    return Task.FromResult(new HttpResponseMessage(UnsignedOriginalStatus ?? HttpStatusCode.Unauthorized));
                if (SignedDerivativeStatus is { } forced) return Task.FromResult(new HttpResponseMessage(forced));
                var id = Regex.Match(rest, @"/v\d+/(?<id>.+)\.\w+$").Groups["id"].Value;
                var found = owner.Assets.ContainsKey(("authenticated", Uri.UnescapeDataString(id)));
                return Task.FromResult(new HttpResponseMessage(found ? HttpStatusCode.OK : HttpStatusCode.NotFound) { Content = new ByteArrayContent([1, 2, 3]) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
