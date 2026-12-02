using System.Net;
using System.Net.Http.Headers;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

public enum IndexFetchStatus
{
    /// <summary>The body was read.</summary>
    Downloaded,

    /// <summary>The server says the copy whose ETag was sent is still current; nothing was read.</summary>
    NotModified,

    Failed,
}

/// <param name="Status">How it went.</param>
/// <param name="ETag">The server's ETag for what was read (or is still current), to send next time.</param>
/// <param name="Problem">Why it failed, in a sentence.</param>
public sealed record IndexFetch(IndexFetchStatus Status, string? ETag = null, string? Problem = null);

/// <summary>Downloads a package index. The index is the same for every machine, so it's fetched by HermitCrab itself,
/// not run on the target; tests pass recorded files.</summary>
public interface IIndexDownloader
{
    /// <summary>GET <paramref name="url"/>, sending <paramref name="etag"/> so an unchanged index isn't downloaded again,
    /// and hand the body to <paramref name="read"/> as it streams in. Never throws for a network failure: that's
    /// <see cref="IndexFetchStatus.Failed"/>.</summary>
    Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default);
}

/// <summary><see cref="IIndexDownloader"/> over HTTPS, gzip-compressed on the wire (formulae.brew.sh's 32 MB
/// <c>formula.json</c> is 5 MB that way).</summary>
public sealed class HttpIndexDownloader : IIndexDownloader
{
    public static HttpIndexDownloader Shared { get; } = new();

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("hermitcrab", typeof(HttpIndexDownloader).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return client;
    }

    public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag))
        {
            request.Headers.IfNoneMatch.Add(tag);
        }

        try
        {
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new IndexFetch(IndexFetchStatus.NotModified, etag);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new IndexFetch(IndexFetchStatus.Failed, Problem: $"{url.Host} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await read(body, ct).ConfigureAwait(false);
            return new IndexFetch(IndexFetchStatus.Downloaded, response.Headers.ETag?.ToString());
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new IndexFetch(IndexFetchStatus.Failed, Problem: e is TaskCanceledException
                ? $"{url.Host} didn't answer in time."
                : $"couldn't reach {url.Host}: {SearchText.Clean(e.Message)}");
        }
    }
}

/// <summary>Where HermitCrab keeps what it can download again: <c>~/Library/Caches/hermitcrab</c> on a Mac,
/// <c>~/.cache/hermitcrab</c> on Linux, <c>%LOCALAPPDATA%\hermitcrab\cache</c> on Windows.</summary>
public static class HermitCrabCache
{
    public static string Directory(TargetInfo target) => target.Os switch
    {
        TargetOs.MacOS => BackendResults.Combine(target.HomeDirectory, "Library/Caches/hermitcrab", target),
        TargetOs.Windows => BackendResults.Combine(target.HomeDirectory, "AppData/Local/hermitcrab/cache", target),
        _ => BackendResults.Combine(target.HomeDirectory, ".cache/hermitcrab", target),
    };
}
