using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace WorkTime.Desktop.Services;

/// <summary>
/// A loopback origin for the common React application. Static responses are
/// cached on disk so an already opened client can start again offline. API
/// requests are forwarded only to the chosen WorkTime server and never cached.
/// </summary>
internal sealed class SharedWebHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly HttpClient _http;
    private readonly Uri _server;
    private readonly string _cacheDirectory;
    private readonly string _bundledDirectory = Path.Combine(AppContext.BaseDirectory, "web-dist");
    private bool _preferBundled;
    public Uri Origin { get; }

    private SharedWebHost(Uri server, int port, string cacheDirectory)
    {
        _server = server;
        _cacheDirectory = cacheDirectory;
        Directory.CreateDirectory(cacheDirectory);
        Origin = new Uri($"http://127.0.0.1:{port}/");
        _http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        }) { Timeout = TimeSpan.FromSeconds(15) };

        var options = new WebApplicationOptions { Args = Array.Empty<string>() };
        var builder = WebApplication.CreateSlimBuilder(options);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        _app = builder.Build();
        _app.Run(HandleAsync);
    }

    public static Uri Normalize(string value)
    {
        value = value.Trim();
        if (!value.Contains("://")) value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Укажите адрес сервера, например http://localhost:8080.");
        return uri;
    }

    public static async Task<SharedWebHost> StartAsync(string address)
    {
        var server = Normalize(address);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri));
        var id = Convert.ToHexString(hash);
        var cacheRoot = Path.Combine(DesktopPaths.DataDirectory, "web-cache");
        Directory.CreateDirectory(cacheRoot);
        var initial = (hash[0] * 256 + hash[1]) % 10000;
        var port = await ReservePortAsync(cacheRoot, id, initial);
        var host = new SharedWebHost(server, port, Path.Combine(cacheRoot, id));
        try
        {
            await host.CheckBundledRevisionAsync();
            await host._app.StartAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<int> ReservePortAsync(string root, string id, int initial)
    {
        for (var offset = 0; offset < 10000; offset++)
        {
            var port = 42000 + (initial + offset) % 10000;
            var owner = Path.Combine(root, $"port-{port}");
            try
            {
                await using var file = new FileStream(owner, FileMode.CreateNew, FileAccess.Write);
                await file.WriteAsync(Encoding.UTF8.GetBytes(id));
            }
            catch (IOException) when (File.Exists(owner)) { }

            if (await File.ReadAllTextAsync(owner) == id) return port;
        }
        throw new InvalidOperationException("Не удалось выделить локальный адрес WorkTime.");
    }

    private static int UiRevision(string html)
    {
        var match = Regex.Match(html, @"name=""worktime-ui-revision""\s+content=""(\d+)""");
        return int.TryParse(match.Groups[1].Value, out var revision) ? revision : 0;
    }

    private async Task CheckBundledRevisionAsync()
    {
        var index = Path.Combine(_bundledDirectory, "index.html");
        if (!File.Exists(index)) return;

        var bundledRevision = UiRevision(await File.ReadAllTextAsync(index));
        if (bundledRevision == 0) return;

        var serverRevision = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await _http.GetAsync(new Uri(_server, "index.html"), timeout.Token);
            if (response.IsSuccessStatusCode)
                serverRevision = UiRevision(await response.Content.ReadAsStringAsync(timeout.Token));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { }

        _preferBundled = bundledRevision > serverRevision;
    }

    private async Task<bool> TryBundledAsync(string path, HttpContext context)
    {
        var relative = path == "/" ? "index.html" : path.TrimStart('/');
        var file = Path.GetFullPath(Path.Combine(_bundledDirectory, relative));
        var root = Path.GetFullPath(_bundledDirectory) + Path.DirectorySeparatorChar;
        if (!file.StartsWith(root, StringComparison.Ordinal) || !File.Exists(file)) return false;

        var types = new FileExtensionContentTypeProvider();
        context.Response.ContentType = types.TryGetContentType(file, out var type)
            ? type : "application/octet-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.ContentLength = new FileInfo(file).Length;
        if (!HttpMethods.IsHead(context.Request.Method))
            await context.Response.SendFileAsync(file, context.RequestAborted);
        return true;
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var path = request.Path.Value ?? "/";
        var api = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase);
        var staticRequest = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        var origin = request.Headers.Origin.ToString();

        if ((!string.IsNullOrEmpty(origin) && origin != Origin.GetLeftPart(UriPartial.Authority)) ||
            !string.Equals(request.Host.Host, "127.0.0.1", StringComparison.Ordinal) ||
            (!api && !staticRequest))
        {
            response.StatusCode = 403;
            return;
        }

        if (!api && !IsStaticPath(path))
        {
            response.StatusCode = 404;
            return;
        }

        if (!api && _preferBundled && await TryBundledAsync(path, context)) return;

        var relative = path + request.QueryString;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)));
        var cacheFile = Path.Combine(_cacheDirectory, key);
        var target = new Uri(_server, relative);
        if (target.Authority != _server.Authority || target.Scheme != _server.Scheme)
        {
            response.StatusCode = 403;
            return;
        }

        try
        {
            using var upstreamRequest = new HttpRequestMessage(new HttpMethod(request.Method), target);
            if (api && request.Headers.TryGetValue("Authorization", out var authorization))
                upstreamRequest.Headers.TryAddWithoutValidation("Authorization", authorization.ToArray());
            if (request.Headers.TryGetValue("Idempotency-Key", out var requestKey))
                upstreamRequest.Headers.TryAddWithoutValidation("Idempotency-Key", requestKey.ToArray());
            if (api && (HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method) ||
                HttpMethods.IsPatch(request.Method) || request.ContentLength > 0))
            {
                upstreamRequest.Content = new StreamContent(request.Body);
                if (request.ContentType is { } type)
                    upstreamRequest.Content.Headers.TryAddWithoutValidation("Content-Type", type);
            }

            using var upstream = await _http.SendAsync(upstreamRequest, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            if (!api && upstream.IsSuccessStatusCode && HttpMethods.IsGet(request.Method))
            {
                var bytes = await upstream.Content.ReadAsByteArrayAsync(context.RequestAborted);
                var contentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
                await CacheAsync(cacheFile, bytes, contentType);
                response.ContentType = contentType;
                response.Headers.CacheControl = "no-cache";
                await response.Body.WriteAsync(bytes, context.RequestAborted);
                return;
            }

            if (!api && (int)upstream.StatusCode >= 500 && await TryCachedAsync(cacheFile, context)) return;

            response.StatusCode = (int)upstream.StatusCode;
            response.ContentType = upstream.Content.Headers.ContentType?.ToString();
            if (upstream.Content.Headers.ContentDisposition is { } disposition)
                response.Headers.ContentDisposition = disposition.ToString();
            if (api) response.Headers.CacheControl = "no-store";
            await upstream.Content.CopyToAsync(response.Body, context.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (context.RequestAborted.IsCancellationRequested || response.HasStarted) return;
            if (!api && await TryCachedAsync(cacheFile, context)) return;
            response.StatusCode = 503;
            response.ContentType = api ? "application/json" : "text/html; charset=utf-8";
            await response.WriteAsync(api
                ? "{\"message\":\"Сервер WorkTime недоступен\"}"
                : "<meta charset=utf-8><h2>Сервер WorkTime недоступен</h2><p>Проверьте адрес сервера и нажмите «Обновить».</p>");
        }
    }

    private static bool IsStaticPath(string path) => path is "/" or "/index.html" or "/service-worker.js" or "/manifest.webmanifest" ||
        path.StartsWith("/assets/", StringComparison.Ordinal) || path.StartsWith("/icons/", StringComparison.Ordinal);

    private static async Task CacheAsync(string file, byte[] bytes, string contentType)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temporary, bytes);
        File.Move(temporary, file, overwrite: true);
        await File.WriteAllTextAsync(file + ".type", contentType);
    }

    private static async Task<bool> TryCachedAsync(string file, HttpContext context)
    {
        if (!File.Exists(file) || !File.Exists(file + ".type")) return false;
        context.Response.ContentType = await File.ReadAllTextAsync(file + ".type");
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.SendFileAsync(file, context.RequestAborted);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _http.Dispose();
    }
}
