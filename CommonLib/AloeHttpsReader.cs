using System.Net;
using System.Net.Http.Headers;

namespace Aloe.CommonLib;

/// <summary>
/// Reads whole files over HTTPS (decision 0114). The certificate is checked by the platform; no credentials and no cookies
/// are sent. A redirection is followed only to another HTTPS address.
/// </summary>
internal sealed class AloeHttpsReader : IDisposable
{
    private static readonly Lazy<AloeHttpsReader> SharedReader = new(() => new AloeHttpsReader(CreateHandler(), TimeSpan.FromSeconds(30)));
    private readonly HttpClient client;
    private readonly TimeSpan patience;

    /// <summary>Creates a reader that gives up when nothing arrives for <paramref name="patience"/>.</summary>
    internal AloeHttpsReader(HttpMessageHandler handler, TimeSpan patience)
    {
        this.patience = patience;
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // Read has its own limit, which also covers the body
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("aloec", null));
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
    }

    /// <summary>The reader used by the commands.</summary>
    internal static AloeHttpsReader Shared => SharedReader.Value;

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(15), MaxAutomaticRedirections = 5, MaxResponseDrainSize = 0, UseCookies = false
    };

    /// <summary>Reads one file of at most <paramref name="limit"/> bytes. Every failure to get it is an <see cref="IOException"/>.</summary>
    internal byte[] Read(string address, long limit)
    {
        using var stalled = new CancellationTokenSource(patience);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = client.Send(request, HttpCompletionOption.ResponseHeadersRead, stalled.Token);
            RequireSuccess(response.StatusCode, address);
            if (response.Content.Headers.ContentLength > limit) throw TooLarge(address, limit);
            using var abort = stalled.Token.Register(response.Dispose); // a blocked read ends only when its connection is closed
            using var input = response.Content.ReadAsStream(stalled.Token);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                stalled.CancelAfter(patience);
                var read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if (output.Length + read > limit) throw TooLarge(address, limit);
                output.Write(buffer, 0, read);
            }
            stalled.Token.ThrowIfCancellationRequested();
            return output.ToArray();
        }
        catch (Exception exception) when (stalled.IsCancellationRequested && exception is not InvalidDataException)
        {
            throw new IOException($"'{address}' could not be read: nothing arrived for {patience.TotalSeconds:0.#} seconds.", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException || exception is IOException and not FileNotFoundException and not UnavailableException)
        {
            throw new IOException($"'{address}' could not be read: {exception.GetBaseException().Message}", exception);
        }
    }

    public void Dispose() => client.Dispose();

    private static void RequireSuccess(HttpStatusCode status, string address)
    {
        if (status == HttpStatusCode.OK) return;
        throw status switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone => new FileNotFoundException($"'{address}' was not found.", address),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new UnavailableException($"'{address}' refused access (HTTP {(int)status}); sources that need authentication are not supported."),
            _ => new UnavailableException($"'{address}' could not be read: the server answered HTTP {(int)status}.")
        };
    }

    private static InvalidDataException TooLarge(string address, long limit) => new($"'{address}' is larger than {limit} bytes.");

    private sealed class UnavailableException(string message) : IOException(message);
}
