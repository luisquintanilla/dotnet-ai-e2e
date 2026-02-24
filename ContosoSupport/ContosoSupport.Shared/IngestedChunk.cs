using System.Text.Json.Serialization;
using Microsoft.Extensions.VectorData;

namespace ContosoSupport.Shared;

public class IngestedChunk
{
    public const int VectorDimensions = 1536; // text-embedding-3-small
    public const string VectorDistanceFunction = DistanceFunction.CosineDistance;
    public const string CollectionName = "contoso-support-chunks";

    [VectorStoreKey(StorageName = "key")]
    [JsonPropertyName("key")]
    public required Guid Key { get; set; }

    [VectorStoreData(StorageName = "documentid")]
    [JsonPropertyName("documentid")]
    public required string DocumentId { get; set; }

    [VectorStoreData(StorageName = "content")]
    [JsonPropertyName("content")]
    public required string Text { get; set; }

    [VectorStoreData(StorageName = "context")]
    [JsonPropertyName("context")]
    public string? Context { get; set; }

    [VectorStoreVector(VectorDimensions, DistanceFunction = VectorDistanceFunction, StorageName = "embedding")]
    [JsonPropertyName("embedding")]
    public string? Vector => Text;
}
