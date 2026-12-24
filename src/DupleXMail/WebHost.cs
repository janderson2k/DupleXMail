using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DupleXMail;

/// <summary>Shows the app's own built-in pages, and nothing else, in a window.</summary>
static class WebHost
{
    public const string Origin = "https://app.duplexmail.example/";
    public static readonly JsonSerializerOptions Js = new(JsonSerializerDefaults.Web);
    static Task<CoreWebView2Environment>? _env;

    public static async Task OpenAsync(WebView2 web, string page, Func<JsonElement, Task> handle)
    {
        await web.EnsureCoreWebView2Async(await (_env ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Data, "WebView2"))));
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = core.Settings.AreDefaultContextMenusEnabled = core.Settings.IsStatusBarEnabled = false;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = Serve(core, e.Request.Uri);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += async (_, e) => { if (e.Source.StartsWith(Origin)) await handle(JsonDocument.Parse(e.WebMessageAsJson).RootElement); };
        core.Navigate(Origin + page);
    }

    public static void Send(WebView2 web, object o) { if (!web.IsDisposed && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o, Js)); }

    static CoreWebView2WebResourceResponse Serve(CoreWebView2 core, string uri)
    {
        var name = uri.StartsWith(Origin) ? "web/" + uri[Origin.Length..].Split('?', '#')[0] : "";
        var s = typeof(WebHost).Assembly.GetManifestResourceStream(name);
        if (s == null) return core.Environment.CreateWebResourceResponse(null, 404, "Not found", "");
        var type = Path.GetExtension(name) switch { ".html" => "text/html; charset=utf-8", ".css" => "text/css", ".js" => "text/javascript", ".woff2" => "font/woff2", _ => "text/plain; charset=utf-8" };
        return core.Environment.CreateWebResourceResponse(s, 200, "OK", $"Content-Type: {type}\nContent-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; connect-src 'self'; img-src 'self' data:");
    }
}
