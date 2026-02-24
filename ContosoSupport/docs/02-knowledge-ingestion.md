# Layer 2: Data Ingestion + Vector Data — The Knowledge Base

> The ingestion pipeline reads Contoso product documentation from markdown files, splits them into semantically coherent chunks, embeds them, and writes them to a SQLite vector store that the Research agent searches at runtime.

## The Problem

An LLM knows nothing about Contoso Electronics products. It was trained on public internet data —
it can tell you about general headphone technology, but it can't answer "Does the X500 support
Bluetooth 5.3?" or "What's the warranty on the H800 Home Hub?"

You need to give the AI your data. But you can't just concatenate all your docs into one giant
prompt — that's expensive, slow, and hits context window limits. Instead, you need a pipeline that:

1. **Reads** product documentation from files
2. **Chunks** documents into semantically meaningful pieces (not arbitrary 500-char splits)
3. **Embeds** each chunk into a vector representation
4. **Stores** the vectors in a searchable database
5. **Searches** at runtime to find the most relevant chunks for a user's question

This is the classic RAG (Retrieval-Augmented Generation) pattern, and this demo implements it using
`Microsoft.Extensions.DataIngestion` and `Microsoft.Extensions.VectorData`.

## How It Solves It

### Two Sub-Systems, One Shared Database

```
   Write Path (Ingestion Worker)              Read Path (AgentWorker)
   ─────────────────────────────              ──────────────────────────

   /data/*.md                                  User question: "X500 battery?"
       │                                              │
       ▼                                              ▼
   ContosoDocumentReader                       IEmbeddingGenerator
       │                                        (auto-embed query)
       ▼                                              │
   SemanticSimilarityChunker                          ▼
   (IEmbeddingGenerator)                  VectorStoreCollection.SearchAsync()
       │                                              │
       ▼                                              ▼
   VectorStoreWriter                          Top 3 matching chunks
       │                                     returned as context
       ▼
   ┌──────────────┐
   │  SQLite Vec  │  ◀──── shared vectorstore.db file
   │  (1536-dim)  │
   └──────────────┘
```

The Ingestion Worker and AgentWorker share the same SQLite database file. Aspire passes the path
via the `VECTOR_DB_PATH` environment variable to both services. The mock documents live inside
the Ingestion project at `ContosoSupport.Ingestion/data/` and are copied to the build output automatically.

### The IngestedChunk Model

Every chunk stored in the vector database is an `IngestedChunk`:

```csharp
// From Shared/IngestedChunk.cs
public class IngestedChunk
{
    public const int VectorDimensions = 1536; // text-embedding-3-small
    public const string VectorDistanceFunction = DistanceFunction.CosineDistance;
    public const string CollectionName = "contoso-support-chunks";

    [VectorStoreKey(StorageName = "key")]
    public required Guid Key { get; set; }

    [VectorStoreData(StorageName = "documentid")]
    public required string DocumentId { get; set; }

    [VectorStoreData(StorageName = "content")]
    public required string Text { get; set; }

    [VectorStoreData(StorageName = "context")]
    public string? Context { get; set; }

    [VectorStoreVector(VectorDimensions, DistanceFunction = VectorDistanceFunction,
        StorageName = "embedding")]
    public string? Vector => Text;
}
```

The critical line is `Vector => Text`. This tells the Vector Data library to auto-embed the `Text`
property using the registered `IEmbeddingGenerator` when writing or searching. You never manually
call an embedding API — the framework handles it transparently.

Design decisions in this model:
- **`VectorDimensions = 1536`** — Matches the `text-embedding-3-small` model output
- **`CosineDistance`** — Standard similarity metric for text embeddings
- **`DocumentId`** — Tracks which source file a chunk came from (for deduplication)
- **`Context`** — Optional field for surrounding context the chunker may provide
- **`Guid Key`** — Unique identifier for each chunk, auto-generated during ingestion

### The Ingestion Pipeline

The `IngestionWorker` is a `BackgroundService` that runs a three-stage pipeline:

```csharp
// From Ingestion/IngestionWorker.cs
using var writer = new VectorStoreWriter<string>(vectorStore,
    dimensionCount: IngestedChunk.VectorDimensions, new()
{
    CollectionName = IngestedChunk.CollectionName,
    DistanceFunction = IngestedChunk.VectorDistanceFunction,
    IncrementalIngestion = true,
});

using var pipeline = new IngestionPipeline<string>(
    reader: new ContosoDocumentReader(dataDir),
    chunker: new SemanticSimilarityChunker(embeddingGenerator,
        new(TiktokenTokenizer.CreateForModel("gpt-4o"))),
    writer: writer,
    loggerFactory: loggerFactory);

await foreach (var result in pipeline.ProcessAsync(dataDir, "*.md", SearchOption.AllDirectories))
{
    logger.LogInformation("Ingested '{DocumentId}': {Succeeded}",
        result.DocumentId, result.Succeeded);
}
```

Three stages in the pipeline:

1. **`ContosoDocumentReader`** — Reads markdown files and normalizes their identifiers to relative
   paths from the data root. Wraps the built-in `MarkdownReader` with path normalization:

   ```csharp
   // From Ingestion/ContosoDocumentReader.cs
   internal sealed class ContosoDocumentReader(DirectoryInfo rootDirectory)
       : IngestionDocumentReader
   {
       private readonly MarkdownReader _markdownReader = new();

       public override Task<IngestionDocument> ReadAsync(
           FileInfo source, string identifier, string? mediaType = null,
           CancellationToken cancellationToken = default)
       {
           var relativePath = Path.GetRelativePath(
               rootDirectory.FullName, source.FullName);
           return ReadAsync(source.OpenRead(), relativePath,
               mediaType ?? "text/markdown", cancellationToken);
       }
   }
   ```

2. **`SemanticSimilarityChunker`** — Instead of splitting on fixed character counts, this chunker
   uses embeddings to find semantic boundaries. It groups sentences that are semantically similar
   into the same chunk, producing more coherent pieces. It uses the `TiktokenTokenizer` to respect
   token limits.

3. **`VectorStoreWriter`** — Writes chunks to the SQLite vector store with `IncrementalIngestion`
   enabled. This means re-running ingestion only processes new or changed documents — it won't
   re-embed unchanged content.

### Progressive Ingestion with FileSystemWatcher

The worker doesn't just run once and exit. It watches for file changes:

```csharp
// From Ingestion/IngestionWorker.cs
using var watcher = new FileSystemWatcher(dataDir.FullName, "*.md")
{
    IncludeSubdirectories = true,
    EnableRaisingEvents = true
};

var changeDetected = new TaskCompletionSource(
    TaskCreationOptions.RunContinuationsAsynchronously);
watcher.Changed += (_, _) => changeDetected.TrySetResult();
watcher.Created += (_, _) => changeDetected.TrySetResult();
watcher.Renamed += (_, _) => changeDetected.TrySetResult();
```

When a markdown file is added or modified, the worker debounces (waits 2 seconds for batch changes
to settle) and re-runs ingestion. With incremental ingestion, only the changed documents are
re-processed. This means you can drop a new product manual into the `data/` directory and the AI will know
about it within seconds — no restart required.

### DI Registration

Both services register the SQLite vector store identically:

```csharp
// From Ingestion/Program.cs
var vectorDbPath = builder.Configuration["VECTOR_DB_PATH"]
    ?? Path.Combine(AppContext.BaseDirectory, "vectorstore.db");
var connectionString = $"Data Source={vectorDbPath}";
builder.Services.AddSqliteVectorStore(_ => connectionString);
builder.Services.AddSqliteCollection<string, IngestedChunk>(
    IngestedChunk.CollectionName, connectionString);

// Data path — defaults to data/ folder within the project output
var dataPath = builder.Configuration["DATA_PATH"]
    ?? Path.Combine(AppContext.BaseDirectory, "data");
builder.Services.AddSingleton(new IngestionOptions { DataPath = dataPath });
```

### Vector Search at Runtime

The Research agent in `AgentWorker` uses the registered `VectorStoreCollection` to search:

```csharp
// From AgentWorker/Program.cs — Research agent tool
var vectorCollection = sp.GetRequiredService<
    VectorStoreCollection<string, IngestedChunk>>();

[Description("Searches Contoso product documentation for relevant information")]
async Task<IEnumerable<string>> SearchDocuments(
    [Description("The search query phrase")] string query)
{
    var results = vectorCollection.SearchAsync(query, top: 3);
    return await results
        .Select(r => $"[{r.Record.DocumentId}]: {r.Record.Text}")
        .ToListAsync();
}
```

When the Research agent calls `SearchDocuments("X500 battery life")`, the vector store:
1. Auto-embeds the query string using `IEmbeddingGenerator`
2. Performs cosine similarity search against all stored chunk embeddings
3. Returns the top 3 most relevant chunks with their source document IDs

The agent then includes these chunks in its response, grounding its answer in actual product docs.

## Key Concepts

- **Semantic chunking > fixed-size splitting** — `SemanticSimilarityChunker` produces coherent chunks that respect meaning boundaries, not arbitrary character counts
- **Auto-embedding via `Vector => Text`** — The `IngestedChunk` model never manually calls the embedding API; the framework handles it through the `IEmbeddingGenerator` in DI
- **Incremental ingestion** — Re-running the pipeline skips unchanged documents, making it efficient for progressive updates
- **Shared SQLite file** — One database serves both write (Ingestion) and read (AgentWorker) paths, coordinated via Aspire's `VECTOR_DB_PATH` environment variable
- **FileSystemWatcher** — New docs are ingested automatically without service restart; debouncing prevents redundant processing
- **`BackgroundService` pattern** — The worker runs as a hosted service that Aspire manages, with proper cancellation token support
