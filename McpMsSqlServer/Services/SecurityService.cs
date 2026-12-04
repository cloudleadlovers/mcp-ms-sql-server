using System.Text.RegularExpressions;
using McpMsSqlServer.Models;

namespace McpMsSqlServer.Services;

public class SecurityService
{
    private readonly ConfigService _configService;
    private static readonly List<string> DangerousPatterns = new()
    {
        @";\s*(DROP|CREATE|ALTER|TRUNCATE|EXEC|EXECUTE)\s",
        @";;\s*(DROP|CREATE|ALTER|TRUNCATE|EXEC|EXECUTE)",
        @"--",
        @"/\*",
        @"xp_cmdshell",
        @"sp_executesql",
        @"sp_MSForEachTable",
        @"OPENROWSET",
        @"OPENDATASOURCE",
        @"OPENQUERY",
        @"\bUNION\s+(ALL\s+)?SELECT\b",
        @"\bBULK\s+INSERT\b",
        @"\bINTO\s+OUTFILE\b",
        @"\bLOAD_FILE\b",
        @"\bEXEC\s*\(",
        @"\bEXECUTE\s*\(",
    };

    public SecurityService(ConfigService configService)
    {
        _configService = configService;
    }

    public (bool IsValid, string? Error) ValidateQuery(string query, string operationType)
    {
        var config = _configService.CurrentConfig;

        if (!config.AllowedOperations.Contains(operationType, StringComparer.OrdinalIgnoreCase))
        {
            return (false, $"Operation '{operationType}' is not allowed in current configuration");
        }

        foreach (var pattern in DangerousPatterns)
        {
            if (Regex.IsMatch(query, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline))
            {
                return (false, "Query contains potentially dangerous SQL patterns");
            }
        }

        if (operationType.Equals("UPDATE", StringComparison.OrdinalIgnoreCase) ||
            operationType.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            if (config.Security.RequireWhereClause && !ContainsWhereClause(query))
            {
                return (false, $"{operationType} operations require a WHERE clause for safety");
            }
        }

        var tablesInQuery = ExtractTableNames(query);
        foreach (var table in tablesInQuery)
        {
            if (config.RestrictedTables.Any(rt => rt.Equals(table, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, $"Access to table '{table}' is restricted");
            }
        }

        return (true, null);
    }

    /// <summary>
    /// Strips all characters except letters, digits, and underscores.
    /// Use for every identifier (table, column, schema) before interpolating into SQL.
    /// </summary>
    public static string SanitizeIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("Identifier cannot be empty");

        var sanitized = Regex.Replace(identifier, @"[^\w]", "");

        if (string.IsNullOrEmpty(sanitized))
            throw new ArgumentException($"Identifier '{identifier}' contains no valid characters");

        return sanitized;
    }

    public bool IsSchemaAllowed(string schema)
    {
        var allowedSchema = _configService.CurrentConfig.AllowedSchema;
        if (string.IsNullOrEmpty(allowedSchema))
            return false; // Empty AllowedSchema = deny all, not allow all

        return schema.Equals(allowedSchema, StringComparison.OrdinalIgnoreCase);
    }

    // Statements that modify data, schema, permissions or server state. Read-only tools must reject them.
    private static readonly Regex WriteKeywords = new(
        @"\b(INSERT|UPDATE|DELETE|MERGE|DROP|CREATE|ALTER|TRUNCATE|EXEC|EXECUTE|GRANT|REVOKE|DENY|BACKUP|RESTORE|DBCC|SHUTDOWN|KILL|RECONFIGURE|USE|DECLARE|SET|INTO)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Ensures the query is a single read-only statement (SELECT or a CTE ending in SELECT).
    /// String literals and bracketed identifiers are stripped first so values like 'DELETE' don't trigger false positives.
    /// </summary>
    public static (bool IsValid, string? Error) ValidateReadOnlyStatement(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return (false, "Query cannot be empty");

        var stripped = Regex.Replace(query, @"'(?:[^']|'')*'", "''");
        stripped = Regex.Replace(stripped, @"\[[^\]]*\]", "[x]").Trim().TrimEnd(';').Trim();

        if (stripped.Contains(';'))
            return (false, "Only a single statement is allowed");

        if (!Regex.IsMatch(stripped, @"^(SELECT|WITH)\b", RegexOptions.IgnoreCase))
            return (false, "Only SELECT queries are allowed in read-only tools");

        var write = WriteKeywords.Match(stripped);
        if (write.Success)
            return (false, $"Keyword '{write.Value.ToUpperInvariant()}' is not allowed in read-only queries");

        return (true, null);
    }

    public async Task<(bool IsValid, string? ErrorMessage)> ValidateQueryAsync(string query)
    {
        return await Task.Run(() =>
        {
            var readOnly = ValidateReadOnlyStatement(query);
            if (!readOnly.IsValid)
                return (readOnly.IsValid, readOnly.Error);

            var result = ValidateQuery(query, "SELECT");
            return (result.IsValid, result.Error);
        });
    }

    public async Task<(bool IsValid, string? ErrorMessage)> ValidateTableAccessAsync(string schema, string tableName)
    {
        return await Task.Run(() =>
        {
            if (!IsSchemaAllowed(schema))
            {
                return (false, $"Access to schema '{schema}' is not allowed");
            }

            // Sanitize to prevent bracket injection
            try
            {
                SanitizeIdentifier(tableName);
            }
            catch (ArgumentException)
            {
                return (false, $"Invalid table name: '{tableName}'");
            }

            var config = _configService.CurrentConfig;
            if (config.RestrictedTables.Any(rt => rt.Equals(tableName, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, $"Access to table '{tableName}' is restricted");
            }

            return (true, (string?)null);
        });
    }

    public async Task<(bool IsValid, string? ErrorMessage)> ValidateWhereClauseAsync(string whereClause)
    {
        return await Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(whereClause))
            {
                return (false, "WHERE clause cannot be empty");
            }

            foreach (var pattern in DangerousPatterns)
            {
                if (Regex.IsMatch(whereClause, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline))
                {
                    return (false, "WHERE clause contains potentially dangerous SQL patterns");
                }
            }

            return (true, (string?)null);
        });
    }

    private bool ContainsWhereClause(string query)
    {
        var wherePattern = @"\bWHERE\s+.+";
        return Regex.IsMatch(query, wherePattern, RegexOptions.IgnoreCase);
    }

    private List<string> ExtractTableNames(string query)
    {
        var tables = new List<string>();
        // Match optional [schema].[table] or just [table] or bare table names
        var patterns = new[]
        {
            @"FROM\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?",
            @"JOIN\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?",
            @"UPDATE\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?",
            @"INSERT\s+INTO\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?",
            @"DELETE\s+FROM\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?"
        };

        foreach (var pattern in patterns)
        {
            var matches = Regex.Matches(query, pattern, RegexOptions.IgnoreCase);
            foreach (Match match in matches)
            {
                if (match.Groups.Count > 1)
                {
                    tables.Add(match.Groups[1].Value);
                }
            }
        }

        return tables.Distinct().ToList();
    }
}
