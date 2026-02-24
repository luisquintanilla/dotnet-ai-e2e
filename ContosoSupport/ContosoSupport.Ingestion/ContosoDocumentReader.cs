using Microsoft.Extensions.DataIngestion;

namespace ContosoSupport.Ingestion;

/// <summary>
/// Reads markdown documents from a directory for ingestion.
/// Normalizes identifiers to relative paths from the data root.
/// </summary>
internal sealed class ContosoDocumentReader(DirectoryInfo rootDirectory) : IngestionDocumentReader
{
    private readonly MarkdownReader _markdownReader = new();

    public override Task<IngestionDocument> ReadAsync(
        FileInfo source, string identifier, string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        // Normalize identifier to relative path
        var relativePath = Path.GetRelativePath(rootDirectory.FullName, source.FullName);
        return ReadAsync(source.OpenRead(), relativePath, mediaType ?? "text/markdown", cancellationToken);
    }

    public override Task<IngestionDocument> ReadAsync(
        Stream source, string identifier, string mediaType,
        CancellationToken cancellationToken = default)
    {
        if (mediaType is "text/markdown" or "text/plain")
        {
            return _markdownReader.ReadAsync(source, identifier, mediaType, cancellationToken);
        }

        throw new InvalidOperationException($"Unsupported media type: {mediaType}. Only markdown is supported.");
    }
}
