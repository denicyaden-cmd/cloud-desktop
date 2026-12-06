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
    public long FolderId { get; init; }
    public UploadStatus Status { get; set; } = UploadStatus.Waiting;
    public long Sent { get; set; }
    public string? Error { get; set; }
    public double Percent => Size <= 0 ? 0 : Math.Min(100, Sent * 100.0 / Size);
    public CancellationTokenSource Cts { get; } = new();
}

public sealed class UploadQueue
{
    public const long ChunkSize = 8 * 1024 * 1024;
    public const long ChunkThreshold = 80 * 1024 * 1024;

    private readonly CloudApi _api;
    private bool _running;

    public event Action? Changed;
    public List<UploadItem> Items { get; } = new();

    public UploadQueue(CloudApi api) => _api = api;

    public void Add(IEnumerable<string> files, long folderId)
    {
        foreach (var path in files)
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
                });
            }
            catch (Exception ex)
            {
                // Нереальная ситуация, но файл мог исчезнуть между выбором и добавлением.
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
        Changed?.Invoke();
        _ = RunAsync();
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
                    if (item.Size > ChunkThreshold)
                        await UploadChunkedAsync(item, ct);
                    else
                        await UploadSingleAsync(item, ct);
                    item.Status = UploadStatus.Done;
                    item.Sent = item.Size;
                }
                catch (OperationCanceledException)
                {
                    item.Status = UploadStatus.Canceled;
                    item.Error = "Отменено";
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
        item.Cts.Cancel();
        if (item.Status == UploadStatus.Waiting) item.Status = UploadStatus.Paused;
        Changed?.Invoke();
    }

    public void Cancel(string id)
    {
        var item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        item.Cts.Cancel();
        item.Status = UploadStatus.Canceled;
        Changed?.Invoke();
    }

    public void Retry(string id)
    {
        var item = Items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        item.Status = UploadStatus.Waiting;
        item.Sent = 0;
        item.Error = null;
        Changed?.Invoke();
        _ = RunAsync();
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
