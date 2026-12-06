using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Treesi.Desktop.Tests;

internal sealed class AuthenticatedGitServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly X509Certificate2 _serverCertificate;
    private int _authorizedRequests;
    private int _rejectedRequests;

    public string AuthorityPath { get; }
    public string Address => _app.Urls.Single() + "/repo.git";
    public int AuthorizedRequests => Volatile.Read(ref _authorizedRequests);
    public int RejectedRequests => Volatile.Read(ref _rejectedRequests);

    public AuthenticatedGitServer(string root, string user, string token)
    {
        AuthorityPath = Path.Combine(root, "test-authority.pem");
        _serverCertificate = CreateCertificate(AuthorityPath);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(_serverCertificate)));
        _app = builder.Build();
        var authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + token));
        _app.MapGet("/repo.git/info/refs", context => HandleAsync(context, root, user, authorization));
        _app.MapPost("/repo.git/git-upload-pack", context => HandleAsync(context, root, user, authorization));
        _app.MapPost("/repo.git/git-receive-pack", context => HandleAsync(context, root, user, authorization));
    }

    public Task StartAsync() => _app.StartAsync();

    private async Task HandleAsync(HttpContext context, string root, string user, string authorization)
    {
        if (context.Request.Headers.Authorization != authorization)
        {
            Interlocked.Increment(ref _rejectedRequests);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"Treesi test\"";
            return;
        }

        Interlocked.Increment(ref _authorizedRequests);
        var start = new ProcessStartInfo("git", "http-backend")
        {
            WorkingDirectory = root,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
        start.Environment["GIT_PROJECT_ROOT"] = root;
        start.Environment["REMOTE_USER"] = user;
        start.Environment["REMOTE_ADDR"] = IPAddress.Loopback.ToString();
        start.Environment["REQUEST_METHOD"] = context.Request.Method;
        start.Environment["PATH_INFO"] = context.Request.Path.Value;
        start.Environment["QUERY_STRING"] = context.Request.QueryString.Value?.TrimStart('?');
        start.Environment["HTTP_GIT_PROTOCOL"] = context.Request.Headers["Git-Protocol"].ToString();
        start.Environment["CONTENT_TYPE"] = context.Request.ContentType;
        start.Environment["CONTENT_LENGTH"] = context.Request.ContentLength?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var process = Process.Start(start)!;
        try
        {
            using var response = new MemoryStream();
            var capture = process.StandardOutput.BaseStream.CopyToAsync(response, deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            using (var input = process.StandardInput.BaseStream)
                await context.Request.Body.CopyToAsync(input, deadline.Token);
            await Task.WhenAll(capture, errors, process.WaitForExitAsync(deadline.Token));

            var data = response.ToArray();
            var headerEnd = data.AsSpan().IndexOf("\r\n\r\n"u8);
            if (headerEnd < 0) throw new InvalidDataException("Git HTTP backend returned an invalid CGI response.");
            foreach (var header in Encoding.ASCII.GetString(data, 0, headerEnd).Split("\r\n"))
            {
                if (header.StartsWith("Content-Type: ", StringComparison.OrdinalIgnoreCase))
                    context.Response.ContentType = header["Content-Type: ".Length..];
                else if (header.StartsWith("Status: ", StringComparison.OrdinalIgnoreCase))
                    context.Response.StatusCode = int.Parse(header.AsSpan("Status: ".Length, 3), System.Globalization.CultureInfo.InvariantCulture);
            }
            var body = data.AsMemory(headerEnd + 4);
            context.Response.ContentLength = body.Length;
            await context.Response.Body.WriteAsync(body, deadline.Token);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static X509Certificate2 CreateCertificate(string authorityPath)
    {
        using var caKey = RSA.Create(2048);
        var authority = new CertificateRequest("CN=Treesi Test Authority", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authority.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        var end = start.AddDays(2);
        using var ca = authority.CreateSelfSigned(start, end);
        File.WriteAllText(authorityPath, ca.ExportCertificatePem());

        using var serverKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var certificate = request.Create(ca, start, end, RandomNumberGenerator.GetBytes(16));
        using var withKey = certificate.CopyWithPrivateKey(serverKey);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _serverCertificate.Dispose();
    }
}
