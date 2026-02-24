using ContosoSupport.Ingestion;
using ContosoSupport.Shared;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel.Connectors.SqliteVec;

var builder = Host.CreateApplicationBuilder(args);
builder.AddServiceDefaults();

// Azure OpenAI client via Aspire integration
var openai = builder.AddAzureOpenAIClient("openai");
openai.AddEmbeddingGenerator("text-embedding-3-small");

// SQLite vector store
var vectorDbPath = builder.Configuration["VECTOR_DB_PATH"]
    ?? Path.Combine(AppContext.BaseDirectory, "vectorstore.db");
var connectionString = $"Data Source={vectorDbPath}";
builder.Services.AddSqliteVectorStore(_ => connectionString);
builder.Services.AddSqliteCollection<string, IngestedChunk>(
    IngestedChunk.CollectionName, connectionString);

// Data path — default to data/ folder within the project
var dataPath = builder.Configuration["DATA_PATH"]
    ?? Path.Combine(AppContext.BaseDirectory, "data");
builder.Services.AddSingleton(new IngestionOptions { DataPath = dataPath });

// Register the ingestion worker
builder.Services.AddHostedService<IngestionWorker>();

var host = builder.Build();
host.Run();
