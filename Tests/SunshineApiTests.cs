using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>A tiny HTTPS server on this PC that answers like Sunshine. The real Sunshine is not touched.</summary>
sealed class FakeSunshineServer : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly X509Certificate2 _certificate;

    public List<string> Requests { get; } = [];
    public string Reply { get; set; } = "200 OK";
    public string Body { get; set; } = """{"status":true,"version":"2026.516.143833"}""";
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string Fingerprint => Core.Fingerprint.Of(_certificate);

    public FakeSunshineServer()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Sunshine Gamestream Host", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        // Windows cannot serve TLS with a key that exists only in memory.
        _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        _listener.Start();
        _ = Serve();
    }

    async Task Serve()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { return; }
            _ = Answer(client);
        }
    }

    async Task Answer(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(_certificate);
                var buffer = new byte[8192];
                var text = new StringBuilder();
                while (true)
                {
                    var read = await tls.ReadAsync(buffer);
                    if (read == 0) return;
                    text.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    var all = text.ToString();
                    var end = all.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (end < 0) continue;
                    var length = all[..end].Split("\r\n")
                        .FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    if (all.Length - end - 4 >= (length is null ? 0 : int.Parse(length.Split(':')[1]))) break;
                }
                lock (Requests) Requests.Add(text.ToString());
                var reply = $"HTTP/1.1 {Reply}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(Body)}\r\nConnection: close\r\n\r\n{Body}";
                await tls.WriteAsync(Encoding.UTF8.GetBytes(reply));
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { }
        }
    }

    public void Dispose()
    {
        _listener.Stop();
        _certificate.Dispose();
    }
}

public sealed class SunshineApiTests : IDisposable
{
    const string Host = "127.0.0.1";
    static readonly SunshineLogin Login = new("admin", "pw:with colon");
    readonly FakeSunshineServer _server = new();
    SunshineApi Api => new(_server.Port);

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Reading_the_fingerprint_sends_nothing()
    {
        Assert.Equal(_server.Fingerprint, await Api.ReadFingerprintAsync(Host));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task The_pin_is_sent_as_sunshine_reads_it()
    {
        Assert.True(await Api.SubmitPinAsync(Host, _server.Fingerprint, Login, "0042", "LAPTOP"));

        var request = Assert.Single(_server.Requests);
        Assert.StartsWith("POST /api/pin HTTP/1.1", request);
        Assert.Contains("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:pw:with colon")), request);
        Assert.Contains("Content-Type: application/json", request);
        Assert.Contains("""{"pin":"0042","name":"LAPTOP"}""", request);
        Assert.DoesNotContain("Origin:", request);   // with it Sunshine would demand a CSRF token
    }

    [Fact]
    public async Task Another_certificate_gets_no_request_at_all()
    {
        var error = await Assert.ThrowsAsync<SunshineApiException>(() => Api.VersionAsync(Host, new string('0', 64), Login));

        Assert.Equal(SunshineApiError.CertificateMismatch, error.Error);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("401 Unauthorized", SunshineApiError.Unauthorized)]
    [InlineData("307 Temporary Redirect", SunshineApiError.NoAccount)]
    [InlineData("403 Forbidden", SunshineApiError.Forbidden)]
    [InlineData("500 Internal Server Error", SunshineApiError.Unexpected)]
    public async Task Replies_become_errors(string status, SunshineApiError expected)
    {
        _server.Reply = status;

        var error = await Assert.ThrowsAsync<SunshineApiException>(() => Api.VersionAsync(Host, _server.Fingerprint, Login));

        Assert.Equal(expected, error.Error);
    }

    [Theory]
    [InlineData("401 Unauthorized", true)]
    [InlineData("307 Temporary Redirect", false)]
    public async Task An_account_is_detected_without_a_login(string status, bool exists)
    {
        _server.Reply = status;

        Assert.Equal(exists, await Api.HasAccountAsync(Host, _server.Fingerprint));
        Assert.DoesNotContain("Authorization", Assert.Single(_server.Requests));
    }

    [Fact]
    public async Task The_version_is_read() =>
        Assert.Equal("2026.516.143833", await Api.VersionAsync(Host, _server.Fingerprint, Login));
}
