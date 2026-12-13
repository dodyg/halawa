using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Halawa;

internal sealed class BrowserCachePolicy
{
    public volatile bool Revalidate;
}

// A private HTTP cache shared by the network paths and tabs in this profile.
internal sealed class BrowserHttpCache
{
    public static BrowserHttpCache Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halawa", "HttpCache"));
    private const int MaxEntryBytes = 4 * 1024 * 1024;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const long MaxDiskEntryBytes = 256L * 1024 * 1024;
    private const long MaxDiskBytes = 1024L * 1024 * 1024;
    private const int MaxEntries = 512;
    private readonly Lock gate = new();
    private readonly List<Entry> entries = [];
    private readonly string? directory;
    private readonly byte[] secret;
    private long generation;
    private long bytes;

    public BrowserHttpCache(string? directory = null)
    {
        secret = RandomNumberGenerator.GetBytes(32);
        if (directory is null) return;
        try
        {
            Directory.CreateDirectory(directory);
            var key = Path.Combine(directory, "key");
            if (!File.Exists(key))
            {
                try { using var file = new FileStream(key, FileMode.CreateNew, FileAccess.Write, FileShare.Read); file.Write(secret); }
                catch (IOException) { }
            }
            var saved = File.ReadAllBytes(key);
            if (saved.Length != 32) return;
            secret = saved;
            this.directory = directory;
            LoadDisk();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string Partition(HttpRequestMessage request)
    {
        var authorization = request.Headers.Authorization?.ToString() ?? "";
        var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : "";
        return Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(authorization + "\0" + cookie)));
    }
    private string? VaryValue(HttpRequestMessage request, string name)
    {
        if (!request.Headers.TryGetValues(name, out var values)) return null;
        return Convert.ToHexString(HMACSHA256.HashData(secret,
            Encoding.UTF8.GetBytes(name.ToLowerInvariant() + "\0" + string.Join(", ", values))));
    }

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
            var bypass = control?.NoStore == true || request.Content is not null ||
                request.Headers.IfMatch.Count != 0 || request.Headers.IfNoneMatch.Count != 0 ||
                request.Headers.IfModifiedSince is not null || request.Headers.IfUnmodifiedSince is not null ||
                request.Headers.Range is { } range && (range.Unit != "bytes" || range.Ranges.Count != 1);
            if (bypass && control?.OnlyIfCached == true)
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { RequestMessage = request };
            if (bypass)
                return await base.SendAsync(request, token);

            var generation = cache.Generation();
            var entry = cache.Find(request);
            if (request.Headers.IfRange is not null && (entry is null || !entry.IfRangeMatches(request.Headers.IfRange)))
                return await base.SendAsync(request, token);
            var now = DateTimeOffset.UtcNow;
            if (entry is not null && entry.Fresh(request, now))
            {
                try { return entry.Response(request, now, cache.directory); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { cache.Remove(entry); entry = null; }
            }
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
            var sent = DateTimeOffset.UtcNow;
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
                var updated = entry.Update(response, DateTimeOffset.UtcNow, sent);
                var cookies = response.Headers.TryGetValues("Set-Cookie", out var setCookies) ? setCookies.ToArray() : [];
                response.Dispose();
                cache.Replace(entry, updated);
                try
                {
                    var cached = updated.Response(request, DateTimeOffset.UtcNow, cache.directory);
                    if (cookies.Length != 0) cached.Headers.TryAddWithoutValidation("Set-Cookie", cookies);
                    return cached;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    cache.Remove(updated);
                    return await base.SendAsync(request, token);
                }
            }

            if (entry is not null && response.StatusCode != HttpStatusCode.NotModified)
                cache.Remove(entry);
            if (CanStore(request, response))
            {
                var original = response.Content;
                var snapshot = Entry.Create(request, response, [], DateTimeOffset.UtcNow, sent, cache.Partition(request),
                    name => cache.VaryValue(request, name));
                var captured = new CapturingContent(original, cache.directory, data => cache.Store(snapshot, data, generation));
                response.Content = captured;
            }
            return response;
        }

        private static bool CanStore(HttpRequestMessage request, HttpResponseMessage response) =>
            (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NonAuthoritativeInformation or HttpStatusCode.NoContent or
                HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.PermanentRedirect or
                HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Gone or HttpStatusCode.RequestUriTooLong or HttpStatusCode.NotImplemented ||
                response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect &&
                    (response.Headers.CacheControl?.MaxAge is not null || response.Content.Headers.Expires is not null) ||
                response.StatusCode == HttpStatusCode.PartialContent &&
                request.Headers.Range is { Unit: "bytes", Ranges.Count: 1 } &&
                response.Content.Headers.ContentRange is { Unit: "bytes", HasRange: true, HasLength: true } &&
                response.Content.Headers.ContentLength is not null && response.Content.Headers.ContentEncoding.Count == 0 &&
                response.Headers.ETag is { IsWeak: false }) && response.Headers.CacheControl?.NoStore != true &&
            !response.Headers.Vary.Contains("*") &&
            !response.Headers.Vary.Any(name => name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("If-Modified-Since", StringComparison.OrdinalIgnoreCase)) &&
            (response.RequestMessage?.RequestUri is null || response.RequestMessage.RequestUri == request.RequestUri) &&
            response.Content.Headers.ContentLength is not > MaxDiskEntryBytes;
    }

    private Entry? Find(HttpRequestMessage request)
    {
        var partition = Partition(request);
        lock (gate) return entries.LastOrDefault(entry => entry.Uri == request.RequestUri && entry.Partition == partition &&
            entry.Matches(name => VaryValue(request, name)) && entry.CanAnswer(request));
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
    private void RemoveLocked(Entry entry)
    {
        if (!entries.Remove(entry)) return;
        bytes -= entry.Size;
        DeleteDisk(entry);
    }
    private void Replace(Entry old, Entry updated)
    {
        lock (gate)
        {
            if (!entries.Contains(old)) return;
            entries.Remove(old);
            bytes -= old.Size;
            if (updated.NoStore) { DeleteDisk(old); return; }
            entries.Add(updated);
            bytes += updated.Size;
            SaveDisk(updated);
        }
    }
    private void Store(Entry snapshot, CapturedBody body, long generation)
    {
        var entry = snapshot with { Body = body.Bytes ?? [], Id = body.Id, Size = body.Size };
        lock (gate)
        {
            if (this.generation != generation ||
                entry.ContentHeaders.TryGetValue("Content-Length", out var lengths) &&
                    (lengths.Length != 1 || !long.TryParse(lengths[0], out var length) || length != entry.Size) ||
                entry.Status == 206 &&
                (entry.RangeStart is null || entry.RangeEnd is null || entry.Total is null ||
                 entry.RangeEnd < entry.RangeStart || entry.RangeEnd >= entry.Total || entry.RangeEnd - entry.RangeStart + 1 != entry.Size))
            { DeleteDisk(entry); return; }
            foreach (var old in entries.Where(e => e.Uri == entry.Uri && e.Partition == entry.Partition &&
                (!e.Vary.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(entry.Vary.Keys) ||
                 e.Vary.All(pair => entry.Vary.GetValueOrDefault(pair.Key) == pair.Value)) &&
                (entry.Status != 206 || e.Status != 206 || entry.ETag is null || e.ETag?.Tag != entry.ETag.Tag ||
                 e.RangeStart == entry.RangeStart && e.RangeEnd == entry.RangeEnd)).ToArray()) RemoveLocked(old);
            var limit = directory is null ? MaxBytes : MaxDiskBytes;
            while (entries.Count > 0 && (entries.Count >= MaxEntries || bytes + entry.Size > limit)) RemoveLocked(entries[0]);
            if (entry.Size > limit) { DeleteDisk(entry); return; }
            entries.Add(entry);
            bytes += entry.Size;
            SaveDisk(entry);
        }
    }

    private void LoadDisk()
    {
        if (directory is null) return;
        // Leave recent files alone: another process may still be writing them.
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-1)) continue;
                var extension = Path.GetExtension(path);
                if (extension == ".tmp" || extension == ".body" && !File.Exists(Path.ChangeExtension(path, ".meta")))
                    File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        foreach (var path in Directory.EnumerateFiles(directory, "*.meta"))
        {
            try
            {
                if (new FileInfo(path).Length > 1_048_576) continue;
                var entry = JsonSerializer.Deserialize(File.ReadAllBytes(path), BrowserCacheJsonContext.Default.Entry);
                if (entry?.Id is not { Length: 32 } id || !Guid.TryParseExact(id, "N", out _) ||
                    entry.Uri is null || !entry.Uri.IsAbsoluteUri || entry.Version is null || entry.Headers is null ||
                    entry.ContentHeaders is null || entry.Vary is null || entry.Partition is null ||
                    Path.GetFileNameWithoutExtension(path) != id || entry.Size < 0 || entry.Size > MaxDiskEntryBytes ||
                    new FileInfo(Path.Combine(directory, id + ".body")).Length != entry.Size) continue;
                entries.Add(entry);
                bytes += entry.Size;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        }
        entries.Sort((a, b) => a.Stored.CompareTo(b.Stored));
        while (entries.Count > MaxEntries || bytes > MaxDiskBytes) RemoveLocked(entries[0]);
    }

    private void SaveDisk(Entry entry)
    {
        if (directory is null || entry.Id is null) return;
        var path = Path.Combine(directory, entry.Id + ".meta");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entry, BrowserCacheJsonContext.Default.Entry));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or JsonException) { }
        finally { try { File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }

    private void DeleteDisk(Entry entry)
    {
        if (directory is null || entry.Id is null) return;
        foreach (var suffix in new[] { ".meta", ".body" })
            try { File.Delete(Path.Combine(directory, entry.Id + suffix)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed record CapturedBody(byte[]? Bytes, string? Id, long Size);

    private sealed class LimitedStream : Stream
    {
        private readonly Stream inner;
        private readonly long length;
        private long remaining;
        public LimitedStream(Stream inner, long length) { this.inner = inner; this.length = length; remaining = length; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
            remaining -= read;
            return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining)], token);
            remaining -= read;
            return read;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => length - remaining; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); GC.SuppressFinalize(this); }
    }

    internal sealed record Entry(Uri Uri, byte[] Body, Version Version, string? Reason,
        Dictionary<string, string[]> Headers, Dictionary<string, string[]> ContentHeaders,
        Dictionary<string, string?> Vary, DateTimeOffset Stored, TimeSpan InitialAge, string Partition, string? Id, long Size,
        int Status, long? RangeStart, long? RangeEnd, long? Total)
    {
        public bool NoStore => Header("Cache-Control") is { } value && CacheControlHeaderValue.TryParse(value, out var cc) && cc.NoStore;
        private string? Header(string name) => Headers.TryGetValue(name, out var values) ? string.Join(", ", values) : null;
        private string? ContentHeader(string name) => ContentHeaders.TryGetValue(name, out var values) ? string.Join(", ", values) : null;
        public EntityTagHeaderValue? ETag => EntityTagHeaderValue.TryParse(Header("ETag"), out var tag) ? tag : null;
        public DateTimeOffset? LastModified => DateTimeOffset.TryParse(ContentHeader("Last-Modified"), out var value) ? value : null;
        public bool Matches(Func<string, string?> value) => Vary.All(pair => value(pair.Key) == pair.Value);
        public bool IfRangeMatches(RangeConditionHeaderValue condition) => condition.EntityTag is { IsWeak: false } tag
            ? ETag is { IsWeak: false } current && current.Tag == tag.Tag
            : condition.Date is { } date && LastModified is { } modified && modified <= date;
        private (long Start, long End)? RequestedRange(HttpRequestMessage request)
        {
            if (request.Headers.Range is not { Unit: "bytes", Ranges.Count: 1 } range) return null;
            var total = Status == 206 ? Total : Size;
            if (total is null or <= 0) return null;
            var item = range.Ranges.Single();
            long start, end;
            if (item.From is { } from) { start = from; end = Math.Min(item.To ?? (total.Value - 1), total.Value - 1); }
            else if (item.To is { } suffix && suffix > 0) { start = Math.Max(0, total.Value - suffix); end = total.Value - 1; }
            else return null;
            return start <= end && start < total ? (start, end) : null;
        }
        public bool CanAnswer(HttpRequestMessage request)
        {
            if (request.Headers.Range is null) return Status != 206;
            if (Status is not (200 or 206)) return false;
            // Automatic decompression removes Content-Length; offsets then refer to a different representation.
            if (!long.TryParse(ContentHeader("Content-Length"), out var length) || length != Size ||
                ContentHeaders.ContainsKey("Content-Encoding")) return false;
            var range = RequestedRange(request);
            return range is { } requested && (Status == 200 ||
                RangeStart <= requested.Start && RangeEnd >= requested.End);
        }
        public bool Fresh(HttpRequestMessage request, DateTimeOffset now)
        {
            var requestControl = request.Headers.CacheControl;
            if (requestControl?.NoCache == true || request.Headers.Pragma.Any(x => x.Name.Equals("no-cache", StringComparison.OrdinalIgnoreCase))) return false;
            var text = Header("Cache-Control");
            if (text is not null && !CacheControlHeaderValue.TryParse(text, out _)) return false;
            CacheControlHeaderValue.TryParse(text, out var control);
            if (control?.NoCache == true) return false;
            var date = DateTimeOffset.TryParse(Header("Date"), out var parsed) ? parsed : Stored;
            var lifetime = control?.MaxAge ?? (ContentHeaders.ContainsKey("Expires")
                ? (DateTimeOffset.TryParse(ContentHeader("Expires"), out var expires) ? expires - date : TimeSpan.Zero)
                : LastModified is { } modified && modified < date
                    ? TimeSpan.FromTicks(Math.Min((date - modified).Ticks / 10, TimeSpan.FromHours(24).Ticks)) : TimeSpan.Zero);
            var age = InitialAge + (now - Stored);
            if (requestControl?.MaxAge is { } max && age > max) return false;
            if (requestControl?.MinFresh is { } min) age += min;
            return age < lifetime;
        }
        public HttpResponseMessage Response(HttpRequestMessage request, DateTimeOffset now, string? directory)
        {
            HttpContent body = Id is not null && directory is not null
                ? new StreamContent(new FileStream(Path.Combine(directory, Id + ".body"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                : new ByteArrayContent(Body);
            var requested = RequestedRange(request);
            if (requested is { } range)
            {
                var stream = body.ReadAsStream();
                stream.Seek(range.Start - (RangeStart ?? 0), SeekOrigin.Begin);
                body = new StreamContent(new LimitedStream(stream, range.End - range.Start + 1));
            }
            var response = new HttpResponseMessage(requested is null ? (HttpStatusCode)Status : HttpStatusCode.PartialContent) { RequestMessage = request, Version = Version, ReasonPhrase = requested is null ? Reason : null, Content = body };
            foreach (var (name, values) in Headers) response.Headers.TryAddWithoutValidation(name, values);
            foreach (var (name, values) in ContentHeaders) response.Content.Headers.TryAddWithoutValidation(name, values);
            if (requested is { } part)
            {
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(part.Start, part.End, Total ?? Size);
                response.Content.Headers.ContentLength = part.End - part.Start + 1;
            }
            response.Headers.Age = InitialAge + (now - Stored);
            return response;
        }
        public static Entry Create(HttpRequestMessage request, HttpResponseMessage response, byte[] body, DateTimeOffset now, DateTimeOffset sent, string partition,
            Func<string, string?> varyValue)
        {
            var headers = Copy(response.Headers);
            foreach (var name in response.Headers.Connection) headers.Remove(name);
            foreach (var name in new[] { "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer", "Transfer-Encoding", "Upgrade" })
                headers.Remove(name);
            headers.Remove("Set-Cookie");
            var contentHeaders = Copy(response.Content.Headers);
            var vary = response.Headers.Vary.Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(name => name, varyValue, StringComparer.OrdinalIgnoreCase);
            var range = response.StatusCode == HttpStatusCode.PartialContent ? response.Content.Headers.ContentRange : null;
            return new(request.RequestUri!, body, response.Version, response.ReasonPhrase, headers, contentHeaders, vary, now, Age(response, now, sent), partition, null, body.Length,
                (int)response.StatusCode, range?.From, range?.To, range?.Length);
        }
        public Entry Update(HttpResponseMessage response, DateTimeOffset now, DateTimeOffset sent)
        {
            var headers = new Dictionary<string, string[]>(Headers, StringComparer.OrdinalIgnoreCase);
            var content = new Dictionary<string, string[]>(ContentHeaders, StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers)
                if (!header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) headers[header.Key] = header.Value.ToArray();
            foreach (var header in response.Content.Headers)
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) content[header.Key] = header.Value.ToArray();
            // A changed Vary cannot safely reuse this entry for a future request.
            if (response.Headers.Vary.Count > 0 && !response.Headers.Vary.Order().SequenceEqual(Vary.Keys.Order(), StringComparer.OrdinalIgnoreCase))
                headers["Cache-Control"] = ["no-store"];
            return this with { Headers = headers, ContentHeaders = content, Stored = now, InitialAge = Age(response, now, sent) };
        }
        private static Dictionary<string, string[]> Copy(HttpHeaders headers) => headers.ToDictionary(h => h.Key, h => h.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        private static TimeSpan Age(HttpResponseMessage response, DateTimeOffset now, DateTimeOffset sent)
        {
            var apparent = response.Headers.Date is { } date && now > date ? now - date : TimeSpan.Zero;
            var corrected = (response.Headers.Age ?? TimeSpan.Zero) + (now > sent ? now - sent : TimeSpan.Zero);
            return corrected > apparent ? corrected : apparent;
        }
    }

    private sealed class CapturingContent : HttpContent
    {
        private readonly HttpContent original;
        private readonly string? directory;
        private readonly Action<CapturedBody> complete;
        public CapturingContent(HttpContent original, string? directory, Action<CapturedBody> complete)
        {
            this.original = original; this.directory = directory; this.complete = complete;
            foreach (var header in original.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        protected override bool TryComputeLength(out long length) { length = original.Headers.ContentLength ?? 0; return original.Headers.ContentLength.HasValue; }
        protected override async Task<Stream> CreateContentReadStreamAsync() => new CaptureStream(await original.ReadAsStreamAsync(), directory, complete);
        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken token) => new CaptureStream(await original.ReadAsStreamAsync(token), directory, complete);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) => await SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            await using var source = await CreateContentReadStreamAsync(token);
            await source.CopyToAsync(stream, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) original.Dispose(); base.Dispose(disposing); }
    }
    private sealed class CaptureStream : Stream
    {
        private readonly Stream source;
        private readonly string? directory;
        private readonly string? id;
        private readonly Action<CapturedBody> complete;
        private Stream? buffer;
        private long used;
        public CaptureStream(Stream source, string? directory, Action<CapturedBody> complete)
        {
            this.source = source; this.directory = directory; this.complete = complete;
            try
            {
                if (directory is null) buffer = new MemoryStream();
                else
                {
                    id = Guid.NewGuid().ToString("N");
                    buffer = new FileStream(Path.Combine(directory, id + ".tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        private void Discard()
        {
            try { buffer?.Dispose(); } catch (IOException) { }
            buffer = null;
            if (directory is not null && id is not null)
                try { File.Delete(Path.Combine(directory, id + ".tmp")); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        private void Capture(ReadOnlySpan<byte> data)
        {
            if (buffer is null) return;
            try
            {
                if (data.Length == 0)
                {
                    if (buffer is MemoryStream memory)
                    {
                        var result = memory.ToArray(); buffer.Dispose(); buffer = null;
                        complete(new CapturedBody(result, null, result.Length));
                    }
                    else
                    {
                        buffer.Dispose(); buffer = null;
                        File.Move(Path.Combine(directory!, id + ".tmp"), Path.Combine(directory!, id + ".body"));
                        complete(new CapturedBody(null, id, used));
                    }
                }
                else if (data.Length > (directory is null ? MaxEntryBytes : MaxDiskEntryBytes) - used) Discard();
                else { buffer.Write(data); used += data.Length; }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Discard(); }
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
        protected override void Dispose(bool disposing) { if (disposing) { Discard(); source.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { Discard(); await source.DisposeAsync(); GC.SuppressFinalize(this); }
    }
}

[JsonSerializable(typeof(BrowserHttpCache.Entry))]
internal partial class BrowserCacheJsonContext : JsonSerializerContext;
