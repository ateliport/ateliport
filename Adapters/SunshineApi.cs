using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

/// <summary>Sunshine's certificate is self-signed, so it is not checked against Windows' trusted list.
/// Instead exactly one certificate, the pinned one, is accepted.</summary>
public sealed class SunshineApi(int port = 47990) : ISunshineApi
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public async Task<string> ReadFingerprintAsync(string host, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, limit.Token);
            string? seen = null;
            await using var tls = new SslStream(tcp.GetStream());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                // Only looks. The connection is closed right after without sending anything.
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is X509Certificate2 c) seen = Fingerprint.Of(c);
                    return true;
                },
            }, limit.Token);
            return seen ?? throw new SunshineApiException(SunshineApiError.Unexpected);
        }
        catch (Exception ex) when (ex is SocketException or IOException or AuthenticationException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new SunshineApiException(SunshineApiError.Unreachable);
        }
    }

    public async Task<bool> HasAccountAsync(string host, string fingerprint, CancellationToken ct = default)
    {
        var (status, _) = await SendAsync(HttpMethod.Get, host, "/api/config", fingerprint, null, null, ct);
        return status switch
        {
            HttpStatusCode.Unauthorized => true,
            HttpStatusCode.TemporaryRedirect => false,   // to the "make an account" page
            HttpStatusCode.Forbidden => throw new SunshineApiException(SunshineApiError.Forbidden),
            _ => throw new SunshineApiException(SunshineApiError.Unexpected),
        };
    }

    public async Task<string> VersionAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default)
    {
        var body = Success(await SendAsync(HttpMethod.Get, host, "/api/config", fingerprint, login, null, ct));
        return Read(body, root => root.GetProperty("version").GetString())
            ?? throw new SunshineApiException(SunshineApiError.Unexpected);
    }

    public async Task<bool> SubmitPinAsync(
        string host, string fingerprint, SunshineLogin login, string pin, string name, CancellationToken ct = default)
    {
        var body = Success(await SendAsync(HttpMethod.Post, host, "/api/pin", fingerprint, login, new { pin, name }, ct));
        return Read(body, root => root.GetProperty("status").GetBoolean());
    }

    public async Task<bool> CreateAccountAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default)
    {
        // Sunshine accepts this without a login only while it has no account yet. No login is sent.
        var body = Success(await SendAsync(HttpMethod.Post, host, "/api/password", fingerprint, null,
            new { newUsername = login.User, newPassword = login.Password, confirmNewPassword = login.Password }, ct));
        return Read(body, root => root.GetProperty("status").GetBoolean());
    }

    static string Success((HttpStatusCode Status, string Body) reply) => reply.Status switch
    {
        HttpStatusCode.OK => reply.Body,
        HttpStatusCode.Unauthorized => throw new SunshineApiException(SunshineApiError.Unauthorized),
        HttpStatusCode.TemporaryRedirect => throw new SunshineApiException(SunshineApiError.NoAccount),
        HttpStatusCode.Forbidden => throw new SunshineApiException(SunshineApiError.Forbidden),
        _ => throw new SunshineApiException(SunshineApiError.Unexpected),
    };

    static T Read<T>(string body, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new SunshineApiException(SunshineApiError.Unexpected);
        }
    }

    async Task<(HttpStatusCode, string)> SendAsync(
        HttpMethod method, string host, string path, string fingerprint, SunshineLogin? login, object? json, CancellationToken ct)
    {
        var mismatch = false;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,   // the login must go to the host only
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    var same = certificate is X509Certificate2 c && Fingerprint.Of(c) == fingerprint;
                    if (!same) mismatch = true;
                    return same;
                },
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout };
        using var request = new HttpRequestMessage(method, new UriBuilder("https", host, port, path).Uri);
        if (login is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{login.User}:{login.Password}")));
        if (json is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        try
        {
            using var response = await client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new SunshineApiException(mismatch ? SunshineApiError.CertificateMismatch : SunshineApiError.Unreachable);
        }
    }
}

public sealed class FilePinStore : IPinStore
{
    const string Name = "certificates.json";
    static Dictionary<string, string> Load() => AppData.Read<Dictionary<string, string>>(Name) ?? [];
    public string? Get(string host) => Load().GetValueOrDefault(host);
    public void Save(string host, string fingerprint) { var all = Load(); all[host] = fingerprint; AppData.Write(Name, all); }
    public void Remove(string host) { var all = Load(); if (all.Remove(host)) AppData.Write(Name, all); }
}
