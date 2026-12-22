using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Nearby;

public sealed class PeerHost(TransferServer server) : IDisposable
{
    public WebView2 View { get; } = new() { Width = 1, Height = 1, Focusable = false };
    private FileStream? outgoing;
    private IncomingFile? incoming;
    private long expected;
    private bool disposed;
    public event Action<string, string>? Status;
    public event Action<string, bool>? Invitation;

    private const string Page = "https://transfer.invalid/";
    public async Task StartAsync(bool automatic)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "随手传", "WebView");
        var env = await CoreWebView2Environment.CreateAsync(null, folder);
        if (disposed) return;
        await View.EnsureCoreWebView2Async(env);
        if (disposed) return;
        var core = View.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.NavigationStarting += (_,args) => args.Cancel = args.Uri != Page;
        core.NewWindowRequested += (_,args) => args.Handled = true;
        core.PermissionRequested += (_,args) => args.State = CoreWebView2PermissionState.Deny;
        core.AddWebResourceRequestedFilter(Page+"*",CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_,args) =>
        {
            var path = new Uri(args.Request.Uri).AbsolutePath;
            var input = path switch
            {
                "/" => new MemoryStream("<!doctype html><meta charset=utf-8><script src='/mqtt.min.js'></script><script src='/peer.js'></script>"u8.ToArray()),
                "/mqtt.min.js" or "/peer.js" => typeof(PeerHost).Assembly.GetManifestResourceStream(path[1..]),
                _ => null
            };
            var type = path == "/" ? "text/html" : "application/javascript";
            args.Response = env.CreateWebResourceResponse(input, input==null?404:200, input==null?"Missing":"OK",
                $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; script-src 'self'; connect-src wss://broker.emqx.io:8084");
        };
        core.WebMessageReceived += Message;
        core.ProcessFailed += (_,_) => Status?.Invoke("浏览器引擎已停止，请重新配对","failed");
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_,args) => ready.TrySetResult(args.IsSuccess);
        core.Navigate(Page);
        if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(15))) throw new IOException("无法加载本地直传页面");
        if (!disposed) Run("offer(" + (automatic ? "true" : "false") + ")");
    }

    public void Accept(string answer) => Run("acceptAnswer(" + JsonSerializer.Serialize(answer) + ")");
    public void Refresh() => Run("refreshList().catch(fail)");
    private void Run(string script)
    {
        if (!disposed && View.CoreWebView2 != null) _ = View.CoreWebView2.ExecuteScriptAsync(script);
    }

    static object Info(SharedFile f) => new { id=f.Id, name=f.File.Name, size=f.File.Length };
    private void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed || e.Source != Page) return;
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var msg = json.RootElement;
        string Get(string name) => msg.GetProperty(name).GetString()!;
        int id = msg.TryGetProperty("id",out var i) ? i.GetInt32() : 0;
        object? result = null;
        string? error = null;
        try
        {
            switch (Get("op"))
            {
                case "status": Status?.Invoke(Get("text"), Get("state")); return;
                case "invite": Invitation?.Invoke(Get("invitation"), msg.GetProperty("publicAddress").GetBoolean()); break;
                case "list": result = server.Files.Select(Info).ToArray(); break;
                case "open":
                    var file = server.Files.FirstOrDefault(f=>f.Id.ToString() == Get("fileId"));
                    if (file == null || !File.Exists(file.File.FullName)) break;
                    outgoing?.Dispose();
                    outgoing = file.File.OpenRead();
                    if (outgoing.Length != file.File.Length) throw new InvalidDataException("文件已变化，请重新添加");
                    result = Info(file);
                    break;
                case "read":
                    if (outgoing == null) throw new InvalidDataException("没有待发送文件");
                    var data = new byte[32768];
                    var n = outgoing.Read(data);
                    result = Convert.ToBase64String(data,0,n);
                    break;
                case "close": outgoing?.Dispose(); outgoing=null; break;
                case "create":
                    incoming?.Dispose();
                    expected = msg.GetProperty("size").GetInt64();
                    incoming = server.Receive(Get("name"),expected);
                    break;
                case "write":
                    var chunk = Convert.FromBase64String(Get("chunk"));
                    if (incoming == null || incoming.Stream.Position + chunk.Length > expected)
                        throw new InvalidDataException("数据长度异常");
                    incoming.Stream.Write(chunk);
                    break;
                case "commit":
                    if (incoming == null) throw new InvalidDataException("没有待保存文件");
                    result = incoming.Complete();
                    incoming.Dispose();
                    incoming=null;
                    break;
                case "abort": CloseFiles(); return;
            }
        }
        catch (Exception ex) { error = ex.Message; CloseFiles(); }
        if (id != 0) View.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id,result,error }));
    }

    private void CloseFiles()
    {
        incoming?.Dispose();
        incoming = null;
        outgoing?.Dispose();
        outgoing = null;
    }
    public void Dispose()
    {
        disposed = true;
        CloseFiles();
        View.Dispose();
    }
}
