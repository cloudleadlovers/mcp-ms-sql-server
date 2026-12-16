using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using McpMsSqlServer.Services;

var builder = Host.CreateApplicationBuilder(args);

// Register services
builder.Services.AddSingleton<ConfigService>();
builder.Services.AddSingleton<DatabaseService>();
builder.Services.AddSingleton<SecurityService>();
builder.Services.AddSingleton<TransactionService>();
builder.Services.AddSingleton<JobService>();

// Add MCP Server
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

// Configure logging — file-based only, nothing to stdout/stderr (STDIO transport)
builder.Logging.ClearProviders();

var logPath = Environment.GetEnvironmentVariable("MCP_LOG_PATH")
    ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

if (!Directory.Exists(logPath))
{
    Directory.CreateDirectory(logPath);
}

// Add file logging via a simple debug provider that writes to a file
builder.Logging.AddDebug();

// Configure minimum log level
var debugMode = Environment.GetEnvironmentVariable("MCP_DEBUG");
builder.Logging.SetMinimumLevel(
    string.Equals(debugMode, "true", StringComparison.OrdinalIgnoreCase)
        ? LogLevel.Debug
        : LogLevel.Warning);

// Add a file-based logger using a custom factory
builder.Services.AddSingleton<ILoggerProvider>(sp =>
    new FileLoggerProvider(Path.Combine(logPath, $"mcp-server-{DateTime.UtcNow:yyyy-MM-dd}.log")));

var host = builder.Build();
await host.RunAsync();

/// <summary>
/// Minimal file logger that writes to a log file without interfering with STDIO transport.
/// </summary>
internal sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _filePath;
    private readonly object _lock = new();

    public FileLoggerProvider(string filePath)
    {
        _filePath = filePath;
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(_filePath, categoryName, _lock);

    public void Dispose() { }
}

internal sealed class FileLogger : ILogger
{
    private readonly string _filePath;
    private readonly string _categoryName;
    private readonly object _lock;

    public FileLogger(string filePath, string categoryName, object lockObj)
    {
        _filePath = filePath;
        _categoryName = categoryName;
        _lock = lockObj;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;

        var message = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff} [{logLevel}] {_categoryName}: {formatter(state, exception)}";
        if (exception != null)
        {
            message += $"\n  Exception: {exception.GetType().Name}: {exception.Message}";
        }

        lock (_lock)
        {
            try
            {
                File.AppendAllText(_filePath, message + Environment.NewLine);
            }
            catch
            {
                // Cannot let logging failures crash the server
            }
        }
    }
}
