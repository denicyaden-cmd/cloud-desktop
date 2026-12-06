using System.IO;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace CloudDesktop.Core;

public enum UploadStatus { Waiting, Running, Paused, Done, Error, Canceled }

public sealed class UploadItem
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Path { get; init; }
    public required string Name { get; init; }
    public long Size { get; init; }
    public long FolderId { get; set; }
    public string RelativeDir { get; init; } = "";
    public UploadStatus Status { get; set; } = UploadStatus.Waiting;
    public long Sent { get; set; }
    public string? Error { get; set; }
    public bool CancelRequested { get; set; }
    public double Percent => Size <= 0 ? 0 : Math.Min(100, Sent * 100.0 / Size);
    public CancellationTokenSource Cts { get; set; } = new();

    public string SizeText => Size < 1024 ? $"{Size} Б"
        : Size < 1048576 ? $"{Size / 1024.0:F1} КБ"
        : Size < 1073741824 ? $"{Size / 1048576.0:F1} МБ"
        : $"{Size / 1073741824.0:F2} ГБ";
    public string PercentText => Status == UploadStatus.Done ? "100%" : $"{Percent:F0}%";
    public string StatusText => Status switch
    {
        UploadStatus.Waiting => "В очереди",
        UploadStatus.Running => "Загрузка",
        UploadStatus.Paused => "Пауза",
        UploadStatus.Done => "Готово",
        UploadStatus.Error => "Ошибка",
        UploadStatus.Canceled => "Отменено",
        _ => "",
    };
}

public sealed class UploadQueue
{
    public const long ChunkSize = 8 * 1024 * 1024;
    public const long ChunkThreshold = 80 * 1024 * 1024;

    private readonly CloudApi _api;
    private readonly Dictionary<string, long> _dirCache = new();
    private bool _running;

    public event Action? Changed;
    public List<UploadItem> Items { get; } = new();

    public UploadQueue(CloudApi api) => _api = api;

    public void Add(IEnumerable<string> paths, long folderId)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) AddDirectory(path, folderId);
            else AddFile(path, folderId, "");
        }
        Changed?.Invoke();
        _ = RunAsync();
    }

    private void AddFile(string path, long folderId, string relativeDir)
    {
        try
        {
            var info = new FileInfo(path);
            Items.Add(new UploadItem
            {
                Path = path,
                Name = info.Name,
                Size = info.Length,
                FolderId = folderId,
                RelativeDir = relativeDir,
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    private void AddDirectory(string root, long folderId)
    {
        try
        {
            var parent = Path.GetDirectoryName(root) ?? root;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                var dir = Path.GetDirectoryName(file) ?? parent;
                var rel = Path.GetRelativePath(parent, dir);
                if (rel == ".") rel = "";
                AddFile(file, folderId, rel.Replace('\\', '/'));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        if (_running) return;
        _running = true;
        try
        {
            foreach (var item in Items.Where(i => i.Status == UploadStatus.Waiting))
            {
                if (ct.IsCancellationRequested) break;
                item.Status = UploadStatus.Running;
                Changed?.Invoke();
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, item.Cts.Token);
                    item.FolderId = await EnsureRemoteDirAsync(item.FolderId, item.RelativeDir, linked.Token);
                    if (item.Size > ChunkThreshold)
                        await UploadChunkedAsync(item, linked.Token);
                    else
                        await UploadSingleAsync(item, linked.Token);
                    item.Status = UploadStatus.Done;
                    item.Sent = item.Size;
                }
                catch (OperationCanceledException)
                {
                    item.Status = item.CancelRequested ? UploadStatus.Canceled : UploadStatus.Paused;
                    item.Error = item.CancelRequested ? "Отменено" : "Пауза";
                }
                catch (Exception ex)
                {
                    item.Status = UploadStatus.Error;
                    item.Error = ex.Message;
                }
                Changed?.Invoke();
            }
        }
        finally { _running = false; }
    }

    public void Pause(string id)
    {
        var item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        item.CancelRequested = false;
        item.Cts.Cancel();
        if (item.Status == UploadStatus.Waiting) item.Status = UploadStatus.Paused;
        Changed?.Invoke();
    }

    public void Cancel(string id)
    {
        var item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        item.CancelRequested = true;
        item.Cts.Cancel();
        item.Status = UploadStatus.Canceled;
        Changed?.Invoke();
    }

    public void Retry(string id)
    {
        var item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        item.Cts.Dispose();
        item.Cts = new CancellationTokenSource();
        item.CancelRequested = false;
        item.Status = UploadStatus.Waiting;
        item.Sent = 0;
        item.Error = null;
        Changed?.Invoke();
        _ = RunAsync();
    }

    public void ClearFinished()
    {
        Items.RemoveAll(i => i.Status is UploadStatus.Done or UploadStatus.Canceled);
        Changed?.Invoke();
    }

    public void CancelAll()
    {
        foreach (var item in Items.Where(i => i.Status is UploadStatus.Waiting or UploadStatus.Running or UploadStatus.Paused))
        {
            item.CancelRequested = true;
            item.Cts.Cancel();
            item.Status = UploadStatus.Canceled;
        }
        Changed?.Invoke();
    }

    private async Task<long> EnsureRemoteDirAsync(long parentId, string relativeDir, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(relativeDir)) return parentId;
        var current = parentId;
        var parts = relativeDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var pathKey = "";
        foreach (var part in parts)
        {
            pathKey = pathKey.Length == 0 ? part : pathKey + "/" + part;
            var key = current + ":" + pathKey;
            if (_dirCache.TryGetValue(key, out var cached))
            {
                current = cached;
                continue;
            }
            var items = await _api.ListAsync(current, ct: ct);
            var existing = items.FirstOrDefault(i => i.IsDir && i.Name == part);
            if (existing != null)
            {
                current = existing.Id;
            }
            else
            {
                var data = await _api.PostAsync("mkdir", new Dictionary<string, object?>
                {
                    ["parent_id"] = current,
                    ["name"] = part,
                }, ct);
                current = data.GetProperty("item").GetProperty("id").GetInt64();
            }
            _dirCache[key] = current;
        }
        return current;
    }

    private async Task UploadSingleAsync(UploadItem item, CancellationToken ct)
    {
        using var fs = File.OpenRead(item.Path);
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent("upload"), "action");
        content.Add(new StringContent(_api.Session.Csrf), "_csrf");
        content.Add(new StringContent(item.FolderId.ToString()), "parent_id");
        var fc = new StreamContent(fs);
        fc.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fc, "files[]", item.Name);
        var r = await _api.Http.PostAsync("/core/api.php", content, ct);
        await EnsureSuccessAsync(r, ct);
        item.Sent = item.Size;
    }

    private async Task UploadChunkedAsync(UploadItem item, CancellationToken ct)
    {
        var uploadId = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var total = (int)Math.Ceiling(item.Size * 1.0 / ChunkSize);
        using var fs = File.OpenRead(item.Path);
        var buffer = new byte[ChunkSize];

        for (var i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var read = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ChunkSize, item.Size - i * ChunkSize)), ct);
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent("upload_chunk"), "action");
            content.Add(new StringContent(_api.Session.Csrf), "_csrf");
            content.Add(new StringContent(uploadId), "upload_id");
            content.Add(new StringContent(i.ToString()), "index");
            content.Add(new StringContent(total.ToString()), "total");
            content.Add(new StringContent(item.Name), "name");
            content.Add(new StringContent(item.Size.ToString()), "size");
            content.Add(new StringContent(item.FolderId.ToString()), "parent_id");
            content.Add(new ByteArrayContent(buffer, 0, read), "chunk", "chunk.bin");

            var r = await _api.Http.PostAsync("/core/api.php", content, ct);
            await EnsureSuccessAsync(r, ct);
            item.Sent = Math.Min(item.Size, (i + 1) * ChunkSize);
            Changed?.Invoke();
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage r, CancellationToken ct)
    {
        var text = await r.Content.ReadAsStringAsync(ct);
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("ok", out var ok) && ok.GetBoolean()) return;
        var error = root.TryGetProperty("error", out var e) ? e.GetString() : $"HTTP {(int)r.StatusCode}";
        throw new ApiException(error ?? "Ошибка загрузки", r.StatusCode);
    }
}
