using System.Text.Json;
using System.Text.RegularExpressions;
using McpMsSqlServer.Models;

namespace McpMsSqlServer.Services;

public class ConfigService
{
    private readonly string _configPath;
    private Dictionary<string, DatabaseConfig> _configurations = new();
    private string _currentConfigName = "project";

    public DatabaseConfig CurrentConfig => GetConfiguration(_currentConfigName);

    public ConfigService()
    {
        var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;

        var projectRoot = baseDirectory;
        if (baseDirectory.Contains("bin"))
        {
            projectRoot = Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", ".."));
        }

        _configPath = Environment.GetEnvironmentVariable("MCP_CONFIG_PATH")
            ?? Path.Combine(projectRoot, "Configurations");

        LoadConfigurations();

        var configName = Environment.GetEnvironmentVariable("MCP_CONFIG_NAME");
        if (!string.IsNullOrEmpty(configName))
        {
            SwitchConfiguration(configName);
        }
    }

    private void LoadConfigurations()
    {
        if (!Directory.Exists(_configPath))
        {
            Directory.CreateDirectory(_configPath);
        }

        var configFiles = Directory.GetFiles(_configPath, "*.json");

        foreach (var file in configFiles)
        {
            try
            {
                var json = File.ReadAllText(file);
                var config = JsonSerializer.Deserialize<DatabaseConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (config == null)
                {
                    throw new InvalidOperationException($"Configuration file '{file}' deserialized to null");
                }

                // Resolve env var placeholders in connection string
                config.ConnectionString = ResolveEnvironmentVariables(config.ConnectionString);

                // Validate required fields
                if (string.IsNullOrWhiteSpace(config.AllowedSchema))
                {
                    throw new InvalidOperationException($"Configuration '{file}' is missing required 'allowedSchema'");
                }

                var configName = Path.GetFileNameWithoutExtension(file);
                _configurations[configName] = config;
            }
            catch (Exception ex)
            {
                // Skip configs with unresolved env vars or other issues
                Console.Error.WriteLine($"WARNING: Skipping configuration {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        if (_configurations.Count == 0)
        {
            _configurations["default"] = CreateDefaultConfig();
        }
    }

    /// <summary>
    /// Replaces ${ENV_VAR_NAME} placeholders with environment variable values.
    /// Throws if a referenced env var is not set.
    /// </summary>
    private static string ResolveEnvironmentVariables(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        return Regex.Replace(value, @"\$\{(\w+)\}", match =>
        {
            var envVarName = match.Groups[1].Value;
            var envValue = Environment.GetEnvironmentVariable(envVarName);
            if (string.IsNullOrEmpty(envValue))
            {
                throw new InvalidOperationException(
                    $"Environment variable '{envVarName}' is not set. Set it before starting the MCP server.");
            }
            return envValue;
        });
    }

    public DatabaseConfig GetConfiguration(string name)
    {
        return _configurations.TryGetValue(name, out var config)
            ? config
            : _configurations["default"];
    }

    public List<string> ListConfigurations()
    {
        return _configurations.Keys.ToList();
    }

    public string SwitchConfiguration(string configName)
    {
        if (_configurations.ContainsKey(configName))
        {
            _currentConfigName = configName;
            return $"Switched to configuration: {configName}";
        }
        return $"Configuration '{configName}' not found. Available: {string.Join(", ", _configurations.Keys)}";
    }

    public string GetCurrentConfigurationInfo()
    {
        var config = CurrentConfig;
        return JsonSerializer.Serialize(new
        {
            Name = config.Name,
            Schema = config.AllowedSchema,
            Permissions = config.Permissions,
            Security = new
            {
                config.Security.RequireWhereClause,
                config.Security.MaxRowsPerQuery,
                config.Security.AuditOperations
            },
            RestrictedTables = config.RestrictedTables,
            AllowedOperations = config.AllowedOperations,
            Jobs = config.Jobs
            // ConnectionString intentionally omitted
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private DatabaseConfig CreateDefaultConfig()
    {
        return new DatabaseConfig
        {
            Name = "Default Configuration",
            ConnectionString = "Server=localhost;Database=TestDB;Integrated Security=true;",
            AllowedSchema = "dbo",
            Permissions = new PermissionSettings
            {
                AllowRead = true,
                AllowWrite = false,
                AllowDelete = false,
                AllowSchemaChanges = false
            },
            Security = new SecuritySettings
            {
                RequireWhereClause = true,
                MaxRowsPerQuery = 100,
                MaxRowsPerUpdate = 10,
                MaxRowsPerDelete = 5,
                AuditOperations = true,
                BackupRecommendations = true
            },
            QuerySettings = new QuerySettings
            {
                TimeoutSeconds = 30,
                EnableQueryPlan = false,
                AllowJoins = true,
                AllowSubqueries = true
            },
            RestrictedTables = new List<string>(),
            AllowedOperations = new List<string> { "SELECT" }
        };
    }
}
