using System.Collections.Immutable;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nearby;

public record SharedFile(Guid Id, FileInfo File)
{
    public string Size => File.Length switch
    {
        < 1024 => $"{File.Length} B",
        < 1048576 => $"{File.Length / 1024d:0.#} KB",
        < 1073741824 => $"{File.Length / 1048576d:0.#} MB",
        _ => $"{File.Length / 1073741824d:0.##} GB"
    };
}

public sealed class TransferServer(IPAddress address, string inbox)
{
    private string key = "";
    // The desktop is the sole writer. Each request sees a snapshot in desktop order.
    private volatile ImmutableList<SharedFile> files = [];
    private WebApplication? app;
    public string Link => $"{app!.Urls.Single()}/#{key}";
    public IPAddress Address { get; } = address;
    public IReadOnlyList<SharedFile> Files => files;
    public string Inbox => inbox;
    public event Action? Connected;
    public event Action<string>? Received;

    public void Share(SharedFile file) => files = files.Add(file);
    public void Unshare(SharedFile file) => files = files.Remove(file);

    public async Task StartAsync(IPAddress? selected = null)
    {
        var host = selected ?? Address;
        key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(host, 0);
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = null;
        });
        app = builder.Build();
        using var resource = typeof(TransferServer).Assembly.GetManifestResourceStream("Nearby.phone.html")!;
        using var reader = new StreamReader(resource);
        var page = reader.ReadToEnd();

        app.Use(async (ctx, next) =>
        {
            var headers = ctx.Response.Headers;
            headers.CacheControl = "no-store";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Content-Security-Policy"] = "default-src 'self'; img-src data:; script-src 'unsafe-inline'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
            if (ctx.Request.Host.Host != host.ToString() ||
                (ctx.Request.Headers.Origin.Count != 0 && ctx.Request.Headers.Origin != $"http://{ctx.Request.Host}"))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            if (ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                && ctx.Request.Headers.Authorization != $"Bearer {key}")
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            await next(ctx);
        });
        app.MapGet("/", () => Results.Content(page, "text/html; charset=utf-8"));
        app.MapGet("/api/files", () =>
        {
            Connected?.Invoke();
            return Results.Json(files.Select(f => new { f.Id, f.File.Name, f.Size }));
        });
        // Each download has its own random, revocable URL so Android can stream it directly to disk.
        app.MapGet("/download/{id:guid}", (Guid id) =>
        {
            var item = files.Find(file => file.Id == id);
            if (item == null || !File.Exists(item.File.FullName))
                return Results.Text("文件已移除，请在电脑上重新选择。", statusCode: 404);
            return Results.File(item.File.FullName, "application/octet-stream", item.File.Name, enableRangeProcessing: true);
        });
        app.MapPost("/api/upload", Upload);
        await app.StartAsync();
    }

    public async Task StopAsync()
    {
        var current = Interlocked.Exchange(ref app, null);
        if (current == null) return;
        await current.StopAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        await current.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<IResult> Upload(HttpRequest request, CancellationToken cancelled)
    {
        if (request.ContentLength is not long size) return Results.BadRequest("文件大小无效");
        try
        {
            using var incoming = Receive(Uri.UnescapeDataString(request.Headers["X-File-Name"].ToString()), size);
            await request.Body.CopyToAsync(incoming.Stream, cancelled);
            cancelled.ThrowIfCancellationRequested();
            return Results.Json(new { name = incoming.Complete() });
        }
        catch (InvalidDataException e) { return Results.BadRequest(e.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Results.Problem("电脑保存失败，请检查剩余空间、文件名长度和文件夹权限");
        }
    }

    public IncomingFile Receive(string name, long size) => new(inbox, name, size, file => Received?.Invoke(file));
}

public sealed class IncomingFile : IDisposable
{
    private readonly string path;
    private readonly string temp;
    private readonly long size;
    private readonly Action<string> saved;
    public FileStream Stream { get; }

    public IncomingFile(string inbox, string name, long size, Action<string> saved)
    {
        name = name.Trim().TrimEnd('.');
        if (name.Length is 0 or > 255 || name.IndexOfAny(['/', '\\']) >= 0 || size < 0)
            throw new InvalidDataException("文件名或大小无效");
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase))
            name = "_" + name;
        this.saved = saved;
        this.size = size;
        Directory.CreateDirectory(inbox);
        path = Path.Combine(inbox, name);
        temp = Path.Combine(inbox, $".{Guid.NewGuid():N}.part");
        Stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
    }

    public string Complete()
    {
        if (Stream.Length != size) throw new InvalidDataException("文件未传完，请重试");
        Stream.Dispose();
        var ext = Path.GetExtension(path);
        for (var n = 1; ; n++)
        {
            var target = n == 1 ? path : $"{path[..^ext.Length]} ({n}){ext}";
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
            saved(Path.GetFileName(target));
            return Path.GetFileName(target);
        }
    }

    public void Dispose()
    {
        Stream.Dispose();
        if (File.Exists(temp)) File.Delete(temp);
    }
}
