using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CloudDesktop.Core;

public sealed class ApiException : Exception
{
    public HttpStatusCode Status { get; }
    public ApiException(string message, HttpStatusCode status = 0) : base(message) => Status = status;
}

public sealed class SessionState
{
    public string Server { get; set; } = "https://cherfam.ru";
    public string Csrf { get; set; } = "";
    public string Login { get; set; } = "";
    public bool IsAuthenticated => !string.IsNullOrEmpty(Csrf);
}

public sealed class CloudApi : IDisposable
{
    private readonly HttpClient _http;
    private readonly CookieContainer _cookies;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public SessionState Session { get; }

    public CloudApi(SessionState? session = null, string? cookieHeader = null)
    {
        Session = session ?? new SessionState();
        _cookies = new CookieContainer();
        var handler = new SocketsHttpHandler { CookieContainer = _cookies, UseCookies = true };
        _http = new HttpClient(handler) { BaseAddress = new Uri(Session.Server) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            foreach (var part in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2)
                    _cookies.Add(new Cookie(kv[0].Trim(), kv[1].Trim(), "/", new Uri(Session.Server).Host));
            }
        }
    }

    public string CookieHeader => string.Join("; ", _cookies.GetCookies(new Uri(Session.Server))
        .Cast<Cookie>().Select(c => $"{c.Name}={c.Value}"));

    public void SetServer(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https")
            throw new ApiException("Адрес сервера должен быть HTTPS");
        Session.Server = url.TrimEnd('/');
        _http.BaseAddress = new Uri(Session.Server);
    }

    public async Task LoginAsync(string login, string password, CancellationToken ct = default)
    {
        var loginPage = await _http.GetAsync("/core/login.php?next=/d/", ct);
        loginPage.EnsureSuccessStatusCode();
        var html = await loginPage.Content.ReadAsStringAsync(ct);
        var csrf = Regex.Match(html, @"name=""_csrf""\s+value=""([^""]+)""", RegexOptions.IgnoreCase);
        if (!csrf.Success)
            csrf = Regex.Match(html, @"value=""([^""]+)""\s+name=""_csrf""", RegexOptions.IgnoreCase);
        if (!csrf.Success) throw new ApiException("Не удалось получить CSRF страницы входа");

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_csrf"] = csrf.Groups[1].Value,
            ["login"] = login,
            ["password"] = password,
            ["next"] = "/d/",
        });
        var response = await _http.PostAsync("/core/login.php", form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (body.Contains("name=\"_csrf\"", StringComparison.OrdinalIgnoreCase) &&
            (body.Contains("Неверный", StringComparison.OrdinalIgnoreCase) ||
             body.Contains("ошибк", StringComparison.OrdinalIgnoreCase)))
            throw new ApiException("Неверный логин или пароль");

        await RefreshCsrfAsync(ct);
        Session.Login = login;
    }

    public async Task RefreshCsrfAsync(CancellationToken ct = default)
    {
        var page = await _http.GetAsync("/d/index.php", ct);
        if (page.StatusCode == HttpStatusCode.Unauthorized || page.StatusCode == HttpStatusCode.Found)
            throw new ApiException("Нужен вход", HttpStatusCode.Unauthorized);
        var html = await page.Content.ReadAsStringAsync(ct);
        var m = Regex.Match(html, @"csrf:\s*""([^""]+)""");
        if (!m.Success) throw new ApiException("Не удалось получить CSRF API");
        Session.Csrf = m.Groups[1].Value;
    }

    public async Task<JsonElement> GetAsync(string action, IDictionary<string, object?>? args = null, CancellationToken ct = default)
    {
        var query = new StringBuilder("action=").Append(Uri.EscapeDataString(action));
        if (args != null)
            foreach (var kv in args)
                if (kv.Value != null)
                    query.Append('&').Append(Uri.EscapeDataString(kv.Key)).Append('=')
                         .Append(Uri.EscapeDataString(Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture)!));

        var r = await _http.GetAsync($"/core/api.php?{query}", ct);
        var doc = await ReadJsonAsync(r, ct);
        EnsureOk(doc);
        return doc.GetProperty("data");
    }

    public async Task<JsonElement> PostAsync(string action, IDictionary<string, object?>? args = null, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("action", action),
            new("_csrf", Session.Csrf),
        };
        if (args != null)
            foreach (var kv in args)
            {
                if (kv.Value == null) continue;
                if (kv.Value is System.Collections.IEnumerable en && kv.Value is not string)
                {
                    foreach (var item in en)
                        if (item != null)
                            form.Add(new(kv.Key + "[]", Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture)!));
                }
                else
                {
                    form.Add(new(kv.Key, Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture)!));
                }
            }

        var r = await _http.PostAsync("/core/api.php", new FormUrlEncodedContent(form), ct);
        if (r.StatusCode == HttpStatusCode.Forbidden)
        {
            await RefreshCsrfAsync(ct);
            form[1] = new("_csrf", Session.Csrf);
            r = await _http.PostAsync("/core/api.php", new FormUrlEncodedContent(form), ct);
        }
        var doc = await ReadJsonAsync(r, ct);
        EnsureOk(doc);
        return doc.GetProperty("data");
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage r, CancellationToken ct)
    {
        var text = await r.Content.ReadAsStringAsync(ct);
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch { throw new ApiException($"Сервер ответил не так (HTTP {(int)r.StatusCode})", r.StatusCode); }
    }

    private static void EnsureOk(JsonElement doc)
    {
        if (!doc.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var error = doc.TryGetProperty("error", out var e) ? e.GetString() : "Ошибка";
            throw new ApiException(error ?? "Ошибка");
        }
    }

    public async Task<List<CloudFile>> ListAsync(long folderId = 0, string sort = "name", string dir = "asc", string? q = null, CancellationToken ct = default)
    {
        var data = await GetAsync("list", new Dictionary<string, object?>
        {
            ["folder_id"] = folderId, ["sort"] = sort, ["dir"] = dir, ["q"] = q,
        }, ct);
        if (!data.TryGetProperty("items", out var items)) return new();
        return items.Deserialize<List<CloudFile>>(JsonOpts) ?? new();
    }

    public async Task<string> DownloadUrlAsync(long id, CancellationToken ct = default)
    {
        var data = await GetAsync("preview", new Dictionary<string, object?> { ["id"] = id }, ct);
        var file = data.GetProperty("file");
        return file.TryGetProperty("raw", out var raw) ? raw.GetString() ?? "" : "";
    }

    public Task MkdirAsync(long parentId, string name, CancellationToken ct = default) =>
        PostAsync("mkdir", new Dictionary<string, object?> { ["parent_id"] = parentId, ["name"] = name }, ct);

    public Task RenameAsync(long id, string name, CancellationToken ct = default) =>
        PostAsync("rename", new Dictionary<string, object?> { ["id"] = id, ["name"] = name }, ct);

    public Task TrashAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        PostAsync("delete", new Dictionary<string, object?> { ["ids"] = ids.ToArray() }, ct);

    public Task RestoreAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        PostAsync("restore", new Dictionary<string, object?> { ["ids"] = ids.ToArray() }, ct);

    public Task DestroyAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        PostAsync("destroy", new Dictionary<string, object?> { ["ids"] = ids.ToArray() }, ct);

    public Task<JsonElement> QuotaAsync(CancellationToken ct = default) => GetAsync("quota", ct: ct);

    public async Task<JsonElement> PreviewAsync(long id, CancellationToken ct = default)
    {
        var data = await GetAsync("preview", new Dictionary<string, object?> { ["id"] = id }, ct);
        return data.GetProperty("file");
    }

    public async Task<List<CloudFile>> BreadcrumbsAsync(long folderId, CancellationToken ct = default)
    {
        var data = await GetAsync("breadcrumbs", new Dictionary<string, object?> { ["folder_id"] = folderId }, ct);
        if (!data.TryGetProperty("breadcrumbs", out var items)) return new();
        return items.Deserialize<List<CloudFile>>(JsonOpts) ?? new();
    }

    public Task MoveAsync(IEnumerable<long> ids, long targetId, CancellationToken ct = default) =>
        PostAsync("move", new Dictionary<string, object?> { ["ids"] = ids.ToArray(), ["target_id"] = targetId }, ct);

    public Task CopyAsync(IEnumerable<long> ids, long targetId, CancellationToken ct = default) =>
        PostAsync("copy", new Dictionary<string, object?> { ["ids"] = ids.ToArray(), ["target_id"] = targetId }, ct);

    public Task TrashEmptyAsync(CancellationToken ct = default) => PostAsync("trash_empty", ct: ct);

    public Task FavSetAsync(IEnumerable<long> ids, bool on, CancellationToken ct = default) =>
        PostAsync("fav_set", new Dictionary<string, object?> { ["ids"] = ids.ToArray(), ["on"] = on ? 1 : 0 }, ct);

    public async Task<List<CloudFile>> FavoritesAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("favorites", ct: ct);
        if (!data.TryGetProperty("items", out var items)) return new();
        return items.Deserialize<List<CloudFile>>(JsonOpts) ?? new();
    }

    public async Task<List<CloudFile>> GalleryAsync(string kind = "media", CancellationToken ct = default)
    {
        var data = await GetAsync("gallery", new Dictionary<string, object?> { ["kind"] = kind }, ct);
        if (!data.TryGetProperty("items", out var items)) return new();
        return items.Deserialize<List<CloudFile>>(JsonOpts) ?? new();
    }

    public Task<JsonElement> ShareUsersAsync(long id, CancellationToken ct = default) =>
        GetAsync("share_users", new Dictionary<string, object?> { ["id"] = id }, ct);

    public Task<JsonElement> UsersListAsync(CancellationToken ct = default) =>
        GetAsync("users_list", ct: ct);

    public Task ShareUserSetAsync(long id, long userId, bool canWrite, CancellationToken ct = default) =>
        PostAsync("share_user_set", new Dictionary<string, object?>
        {
            ["id"] = id,
            ["user_id"] = userId,
            ["on"] = 1,
            ["can_write"] = canWrite ? 1 : 0,
        }, ct);

    public Task ShareUserRemoveAsync(long id, long userId, CancellationToken ct = default) =>
        PostAsync("share_user_set", new Dictionary<string, object?>
        {
            ["id"] = id,
            ["user_id"] = userId,
            ["on"] = 0,
        }, ct);

    public HttpClient Http => _http;

    public void Dispose() => _http.Dispose();
}
