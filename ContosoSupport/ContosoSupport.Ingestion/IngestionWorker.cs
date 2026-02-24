using ContosoSupport.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;

namespace ContosoSupport.Ingestion;

public class IngestionWorker(
    VectorStore vectorStore,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IngestionOptions options,
    ILoggerFactory loggerFactory,
    ILogger<IngestionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dataDir = new DirectoryInfo(options.DataPath);
        if (!dataDir.Exists)
        {
            logger.LogWarning("Data directory {DataPath} does not exist. Waiting for it to appear...", options.DataPath);
            while (!dataDir.Exists && !stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                dataDir.Refresh();
            }
        }

        // Run initial ingestion
        await RunIngestionAsync(dataDir, stoppingToken);

        // Watch for changes
        using var watcher = new FileSystemWatcher(dataDir.FullName, "*.md")
        {
            IncludeSubdirectories = true,
            EnableRaisingEvents = true
        };

        var changeDetected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, _) => changeDetected.TrySetResult();
        watcher.Created += (_, _) => changeDetected.TrySetResult();
        watcher.Renamed += (_, _) => changeDetected.TrySetResult();

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.WhenAny(changeDetected.Task, Task.Delay(Timeout.Infinite, stoppingToken));
            if (stoppingToken.IsCancellationRequested) break;

            // Debounce — wait a bit for batch file changes
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            changeDetected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            logger.LogInformation("File changes detected, re-running ingestion...");
            await RunIngestionAsync(dataDir, stoppingToken);
        }
    }

    private async Task RunIngestionAsync(DirectoryInfo dataDir, CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting ingestion from {DataPath}...", dataDir.FullName);

        try
        {
            using var writer = new VectorStoreWriter<string>(vectorStore, dimensionCount: IngestedChunk.VectorDimensions, new()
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
                logger.LogInformation("Ingested '{DocumentId}': {Succeeded}", result.DocumentId, result.Succeeded);
            }
            logger.LogInformation("Ingestion completed successfully.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ingestion failed.");
        }
    }
}
