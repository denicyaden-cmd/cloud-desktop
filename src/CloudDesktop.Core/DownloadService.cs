using System.IO;
using System.Net;
using System.Net.Http;

namespace CloudDesktop.Core;

public sealed class DownloadService
{
    private readonly CloudApi _api;
    public DownloadService(CloudApi api) => _api = api;

    public async Task<string> DownloadAsync(CloudFile file, string targetPath, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var url = string.IsNullOrEmpty(file.Raw)
            ? await _api.DownloadUrlAsync(file.Id, ct)
            : file.Raw;
        if (string.IsNullOrEmpty(url)) throw new ApiException("Нет ссылки на файл");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            uri = new Uri(new Uri(_api.Session.Server), url);

        var finalPath = targetPath;
        var partPath = targetPath + ".part";
        long offset = 0;
        if (File.Exists(partPath)) offset = new FileInfo(partPath).Length;

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        if (offset > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
        using var response = await _api.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent)
            offset = 0;

        response.EnsureSuccessStatusCode();
        var mode = offset > 0 ? FileMode.Append : FileMode.Create;
        await using var fs = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, 81920, true);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long total = offset;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
            progress?.Report(total);
        }
        await fs.FlushAsync(ct);
        fs.Dispose();

        if (File.Exists(finalPath)) File.Delete(finalPath);
        File.Move(partPath, finalPath, true);
        return finalPath;
    }

    public async Task<string> DownloadZipAsync(IEnumerable<long> ids, string targetPath,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("_csrf", _api.Session.Csrf),
        };
        foreach (var id in ids)
            form.Add(new("ids[]", id.ToString()));

        var partPath = targetPath + ".part";
        if (File.Exists(partPath)) File.Delete(partPath);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/core/download-zip.php")
        {
            Content = new FormUrlEncodedContent(form),
        };
        using var response = await _api.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            throw new ApiException(text.Length > 300 ? text[..300] : text, response.StatusCode);
        }

        await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
            progress?.Report(total);
        }
        await fs.FlushAsync(ct);
        fs.Dispose();

        if (File.Exists(targetPath)) File.Delete(targetPath);
        File.Move(partPath, targetPath, true);
        return targetPath;
    }

    public string AbsoluteUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.ToString()
            : new Uri(new Uri(_api.Session.Server), url).ToString();
}
