using System.Text.Json.Serialization;

namespace CloudDesktop.Core;

public sealed class CloudFile
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("parent_id")] public long? ParentId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("is_dir")] public bool IsDir { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("mime")] public string? Mime { get; set; }
    [JsonPropertyName("ext")] public string? Ext { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("created_at")] public string? CreatedAt { get; set; }
    [JsonPropertyName("modified_at")] public string? ModifiedAt { get; set; }
    [JsonPropertyName("thumb")] public string? Thumb { get; set; }
    [JsonPropertyName("raw")] public string? Raw { get; set; }
    [JsonPropertyName("shared")] public bool Shared { get; set; }
    [JsonPropertyName("shared_with_me")] public bool SharedWithMe { get; set; }
    [JsonPropertyName("can_write")] public bool CanWrite { get; set; }
    [JsonPropertyName("owner")] public string? Owner { get; set; }
    [JsonPropertyName("owner_name")] public string? OwnerName { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
}

public sealed class ListResponse
{
    [JsonPropertyName("folder_id")] public long FolderId { get; set; }
    [JsonPropertyName("items")] public List<CloudFile> Items { get; set; } = new();
}
