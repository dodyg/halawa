using System.Net;
using System.Net.Http.Headers;

namespace Halawa;

internal sealed class BrowserCachePolicy
{
    public volatile bool Revalidate;
}

// A bounded, private, in-memory HTTP cache shared by the network paths in one tab.
internal sealed class BrowserHttpCache
{
    public static BrowserHttpCache Shared { get; } = new();
    private const int MaxEntryBytes = 4 * 1024 * 1024;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxEntries = 256;
    private readonly Lock gate = new();
    private readonly List<Entry> entries = [];
    private long generation;
    private int bytes;

    public HttpMessageHandler Wrap(HttpMessageHandler inner, BrowserCachePolicy? policy = null) => new Handler(this, inner, policy);

    private sealed class Handler(BrowserHttpCache cache, HttpMessageHandler inner, BrowserCachePolicy? policy) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (policy?.Revalidate != true)
                return await SendCoreAsync(request, token);
            var original = request.Headers.CacheControl?.ToString();
            var control = original is null ? new CacheControlHeaderValue() : CacheControlHeaderValue.Parse(original);
            control.NoCache = true;
            request.Headers.CacheControl = control;
            try { return await SendCoreAsync(request, token); }
            finally { request.Headers.CacheControl = original is null ? null : CacheControlHeaderValue.Parse(original); }
        }

        private async Task<HttpResponseMessage> SendCoreAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri;
            if (uri is null || uri.Scheme is not ("http" or "https"))
                return await base.SendAsync(request, token);
            if (request.Method != HttpMethod.Get)
            {
                var result = await base.SendAsync(request, token);
                if (request.Method != HttpMethod.Head && request.Method != HttpMethod.Options && request.Method != HttpMethod.Trace && (int)result.StatusCode < 400)
                    cache.Invalidate(uri);
                return result;
            }

            var control = request.Headers.CacheControl;
            var bypass = control?.NoStore == true || request.Content is not null || request.Headers.Authorization is not null || request.Headers.Contains("Cookie") ||
                request.Headers.Range is not null || request.Headers.IfMatch.Count != 0 || request.Headers.IfNoneMatch.Count != 0 ||
                request.Headers.IfModifiedSince is not null || request.Headers.IfUnmodifiedSince is not null || request.Headers.IfRange is not null;
            if (bypass && control?.OnlyIfCached == true)
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { RequestMessage = request };
            if (bypass)
                return await base.SendAsync(request, token);

            var generation = cache.Generation();
            var entry = cache.Find(request);
            var now = DateTimeOffset.UtcNow;
            if (entry is not null && entry.Fresh(request, now))
                return entry.Response(request, now);
            if (control?.OnlyIfCached == true)
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { RequestMessage = request };

            var validating = entry is not null && (entry.ETag is not null || entry.LastModified is not null);
            if (validating)
            {
                if (entry!.ETag is not null)
                    request.Headers.IfNoneMatch.Add(entry.ETag);
                else
                    request.Headers.IfModifiedSince = entry.LastModified;
            }
            HttpResponseMessage response;
            try { response = await base.SendAsync(request, token); }
            finally
            {
                if (validating)
                {
                    request.Headers.IfNoneMatch.Clear();
                    request.Headers.IfModifiedSince = null;
                }
            }

            if (response.StatusCode == HttpStatusCode.NotModified && entry is not null && validating)
            {
                // A conflicting validator cannot freshen the selected representation.
                if (response.Headers.ETag is not null &&
                    (entry.ETag is null || response.Headers.ETag.Tag != entry.ETag.Tag))
                {
                    response.Dispose();
                    cache.Remove(entry);
                    return await base.SendAsync(request, token);
                }
                var updated = entry.Update(response, DateTimeOffset.UtcNow);
                response.Dispose();
                cache.Replace(entry, updated);
                return updated.Response(request, DateTimeOffset.UtcNow);
            }

            if (entry is not null && response.StatusCode != HttpStatusCode.NotModified)
                cache.Remove(entry);
            if (CanStore(request, response))
            {
                var original = response.Content;
                var snapshot = Entry.Create(request, response, [], DateTimeOffset.UtcNow);
                var captured = new CapturingContent(original, MaxEntryBytes, data => cache.Store(snapshot, data, generation));
                response.Content = captured;
            }
            return response;
        }

        private static bool CanStore(HttpRequestMessage request, HttpResponseMessage response) =>
            response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore != true &&
            !response.Headers.Contains("Set-Cookie") && !response.Headers.Vary.Contains("*") &&
            response.Content.Headers.ContentLength is not > MaxEntryBytes &&
            (response.RequestMessage?.RequestUri is null || response.RequestMessage.RequestUri == request.RequestUri) &&
            (response.Headers.CacheControl?.MaxAge is not null || response.Content.Headers.Expires is not null ||
             response.Headers.ETag is not null || response.Content.Headers.LastModified is not null || response.Headers.CacheControl?.NoCache == true);
    }

    private Entry? Find(HttpRequestMessage request)
    {
        lock (gate) return entries.LastOrDefault(entry => entry.Uri == request.RequestUri && entry.Matches(request));
    }
    private void Invalidate(Uri uri)
    {
        lock (gate)
        {
            foreach (var entry in entries.Where(e => e.Uri == uri).ToArray()) RemoveLocked(entry);
            generation++;
        }
    }
    private long Generation() { lock (gate) return generation; }
    private void Remove(Entry entry) { lock (gate) RemoveLocked(entry); }
    private void RemoveLocked(Entry entry) { if (entries.Remove(entry)) bytes -= entry.Body.Length; }
    private void Replace(Entry old, Entry updated)
    {
        lock (gate)
        {
            if (!entries.Contains(old)) return;
            RemoveLocked(old);
            if (updated.NoStore) return;
            entries.Add(updated);
            bytes += updated.Body.Length;
        }
    }
    private void Store(Entry snapshot, byte[] body, long generation)
    {
        var entry = snapshot with { Body = body };
        lock (gate)
        {
            if (this.generation != generation) return;
            foreach (var old in entries.Where(e => e.Uri == entry.Uri &&
                (!e.Vary.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(entry.Vary.Keys) ||
                 e.Vary.All(pair => entry.Vary.GetValueOrDefault(pair.Key) == pair.Value))).ToArray()) RemoveLocked(old);
            while (entries.Count >= MaxEntries || bytes + body.Length > MaxBytes) RemoveLocked(entries[0]);
            entries.Add(entry);
            bytes += body.Length;
        }
    }

    private sealed record Entry(Uri Uri, byte[] Body, Version Version, string? Reason,
        Dictionary<string, string[]> Headers, Dictionary<string, string[]> ContentHeaders,
        Dictionary<string, string?> Vary, DateTimeOffset Stored, TimeSpan InitialAge)
    {
        public bool NoStore => Header("Cache-Control") is { } value && CacheControlHeaderValue.TryParse(value, out var cc) && cc.NoStore;
        private string? Header(string name) => Headers.TryGetValue(name, out var values) ? string.Join(", ", values) : null;
        private string? ContentHeader(string name) => ContentHeaders.TryGetValue(name, out var values) ? string.Join(", ", values) : null;
        public EntityTagHeaderValue? ETag => EntityTagHeaderValue.TryParse(Header("ETag"), out var tag) ? tag : null;
        public DateTimeOffset? LastModified => DateTimeOffset.TryParse(ContentHeader("Last-Modified"), out var value) ? value : null;
        public bool Matches(HttpRequestMessage request) => Vary.All(pair => RequestValue(request, pair.Key) == pair.Value);
        private static string? RequestValue(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;
        public bool Fresh(HttpRequestMessage request, DateTimeOffset now)
        {
            var requestControl = request.Headers.CacheControl;
            if (requestControl?.NoCache == true || request.Headers.Pragma.Any(x => x.Name.Equals("no-cache", StringComparison.OrdinalIgnoreCase))) return false;
            var text = Header("Cache-Control");
            CacheControlHeaderValue.TryParse(text, out var control);
            if (control?.NoCache == true) return false;
            var date = DateTimeOffset.TryParse(Header("Date"), out var parsed) ? parsed : Stored;
            var lifetime = control?.MaxAge ?? (DateTimeOffset.TryParse(ContentHeader("Expires"), out var expires) ? expires - date : TimeSpan.Zero);
            var age = InitialAge + (now - Stored);
            if (requestControl?.MaxAge is { } max && age > max) return false;
            if (requestControl?.MinFresh is { } min) age += min;
            return age < lifetime;
        }
        public HttpResponseMessage Response(HttpRequestMessage request, DateTimeOffset now)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Version = Version, ReasonPhrase = Reason, Content = new ByteArrayContent(Body) };
            foreach (var (name, values) in Headers) response.Headers.TryAddWithoutValidation(name, values);
            foreach (var (name, values) in ContentHeaders) response.Content.Headers.TryAddWithoutValidation(name, values);
            response.Headers.Age = InitialAge + (now - Stored);
            return response;
        }
        public static Entry Create(HttpRequestMessage request, HttpResponseMessage response, byte[] body, DateTimeOffset now)
        {
            var headers = Copy(response.Headers);
            foreach (var name in response.Headers.Connection) headers.Remove(name);
            foreach (var name in new[] { "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer", "Transfer-Encoding", "Upgrade" })
                headers.Remove(name);
            var contentHeaders = Copy(response.Content.Headers);
            var vary = response.Headers.Vary.Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(name => name, name => RequestValue(request, name), StringComparer.OrdinalIgnoreCase);
            return new(request.RequestUri!, body, response.Version, response.ReasonPhrase, headers, contentHeaders, vary, now, Age(response, now));
        }
        public Entry Update(HttpResponseMessage response, DateTimeOffset now)
        {
            var headers = new Dictionary<string, string[]>(Headers, StringComparer.OrdinalIgnoreCase);
            var content = new Dictionary<string, string[]>(ContentHeaders, StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers) headers[header.Key] = header.Value.ToArray();
            foreach (var header in response.Content.Headers)
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) content[header.Key] = header.Value.ToArray();
            // A changed Vary cannot safely reuse this entry for a future request.
            if (response.Headers.Vary.Count > 0 && !response.Headers.Vary.Order().SequenceEqual(Vary.Keys.Order(), StringComparer.OrdinalIgnoreCase))
                headers["Cache-Control"] = ["no-store"];
            return this with { Headers = headers, ContentHeaders = content, Stored = now, InitialAge = Age(response, now) };
        }
        private static Dictionary<string, string[]> Copy(HttpHeaders headers) => headers.ToDictionary(h => h.Key, h => h.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        private static TimeSpan Age(HttpResponseMessage response, DateTimeOffset now)
        {
            var apparent = response.Headers.Date is { } date && now > date ? now - date : TimeSpan.Zero;
            return response.Headers.Age is { } age && age > apparent ? age : apparent;
        }
    }

    private sealed class CapturingContent : HttpContent
    {
        private readonly HttpContent original;
        private readonly int limit;
        private readonly Action<byte[]> complete;
        public CapturingContent(HttpContent original, int limit, Action<byte[]> complete)
        {
            this.original = original; this.limit = limit; this.complete = complete;
            foreach (var header in original.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        protected override bool TryComputeLength(out long length) { length = original.Headers.ContentLength ?? 0; return original.Headers.ContentLength.HasValue; }
        protected override async Task<Stream> CreateContentReadStreamAsync() => new CaptureStream(await original.ReadAsStreamAsync(), limit, complete);
        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken token) => new CaptureStream(await original.ReadAsStreamAsync(token), limit, complete);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) => await SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            await using var source = await CreateContentReadStreamAsync(token);
            await source.CopyToAsync(stream, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) original.Dispose(); base.Dispose(disposing); }
    }
    private sealed class CaptureStream(Stream source, int limit, Action<byte[]> complete) : Stream
    {
        private MemoryStream? buffer = new();
        private void Capture(ReadOnlySpan<byte> data)
        {
            if (buffer is null) return;
            if (data.Length == 0) { var result = buffer.ToArray(); buffer.Dispose(); buffer = null; complete(result); }
            else if (data.Length > limit - buffer.Length) { buffer.Dispose(); buffer = null; }
            else buffer.Write(data);
        }
        public override int Read(byte[] bytes, int offset, int count) { var n = source.Read(bytes, offset, count); if (count != 0) Capture(bytes.AsSpan(offset, n)); return n; }
        public override int Read(Span<byte> bytes) { var n = source.Read(bytes); if (bytes.Length != 0) Capture(bytes[..n]); return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> bytes, CancellationToken token = default) { var n = await source.ReadAsync(bytes, token); if (bytes.Length != 0) Capture(bytes.Span[..n]); return n; }
        public override Task<int> ReadAsync(byte[] bytes, int offset, int count, CancellationToken token) => ReadAsync(bytes.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => source.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] bytes, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { buffer?.Dispose(); source.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { buffer?.Dispose(); await source.DisposeAsync(); GC.SuppressFinalize(this); }
    }
}
