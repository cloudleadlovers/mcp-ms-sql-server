namespace McpMsSqlServer.Models;

public class DatabaseConfig
{
    public string Name { get; set; } = string.Empty;
    public string ConnectionString { get; set; } = string.Empty;
    public string AllowedSchema { get; set; } = string.Empty;
    public PermissionSettings Permissions { get; set; } = new();
    public SecuritySettings Security { get; set; } = new();
    public QuerySettings QuerySettings { get; set; } = new();
    public List<string> RestrictedTables { get; set; } = new();
    public List<string> AllowedOperations { get; set; } = new();
    public JobSettings Jobs { get; set; } = new();
}

/// <summary>
/// SQL Server Agent job management. Off by default.
/// The MCP only creates, changes, starts or deletes jobs whose name starts with NamePrefix
/// and that are owned by the login of the connection string. Steps are always T-SQL.
/// </summary>
public class JobSettings
{
    public bool Enabled { get; set; } = false;
    public string NamePrefix { get; set; } = "mcp_";
    /// <summary>Databases job steps may run in. Empty = only the connection string's database.</summary>
    public List<string> AllowedDatabases { get; set; } = new();
    public bool AllowDelete { get; set; } = false;
    public int MaxSteps { get; set; } = 20;
    public int MaxWaitSeconds { get; set; } = 300;
}

public class PermissionSettings
{
    public bool AllowRead { get; set; } = true;
    public bool AllowWrite { get; set; } = false;
    public bool AllowDelete { get; set; } = false;
    public bool AllowSchemaChanges { get; set; } = false;
}

public class SecuritySettings
{
    public bool RequireWhereClause { get; set; } = true;
    public int MaxRowsPerQuery { get; set; } = 1000;
    public int MaxRowsPerUpdate { get; set; } = 100;
    public int MaxRowsPerDelete { get; set; } = 10;
    public bool AuditOperations { get; set; } = true;
    public bool BackupRecommendations { get; set; } = true;
}

public class QuerySettings
{
    public int TimeoutSeconds { get; set; } = 30;
    public bool EnableQueryPlan { get; set; } = false;
    public bool AllowJoins { get; set; } = true;
    public bool AllowSubqueries { get; set; } = true;
}