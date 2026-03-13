using ModelContextProtocol.Server;
using McpMsSqlServer.Services;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using System.Data;

namespace McpMsSqlServer.Tools;

[McpServerToolType]
public static class DeleteTools
{
    [McpServerTool]
    [Description("Delete records from a table within the configured schema")]
    public static async Task<string> DeleteRecords(
        [Description("The table name to delete from")] string tableName,
        [Description("WHERE clause conditions (required for safety)")] string whereClause,
        [Description("Whether to use a transaction (default: true)")] bool useTransaction,
        DatabaseService databaseService,
        ConfigService configService,
        SecurityService securityService,
        TransactionService transactionService)
    {
        try
        {
            var config = configService.CurrentConfig;
            if (!config.Permissions.AllowDelete)
            {
                return JsonSerializer.Serialize(new { error = "Delete operations are not allowed for this configuration" });
            }

            if (string.IsNullOrWhiteSpace(whereClause))
            {
                return JsonSerializer.Serialize(new { error = "WHERE clause is required for DELETE operations to prevent accidental mass deletion" });
            }

            var schemaName = config.AllowedSchema;

            var validationResult = await securityService.ValidateTableAccessAsync(schemaName, tableName);
            if (!validationResult.IsValid)
            {
                return JsonSerializer.Serialize(new { error = validationResult.ErrorMessage });
            }

            // Sanitize identifiers
            var safeSchema = SecurityService.SanitizeIdentifier(schemaName);
            var safeTable = SecurityService.SanitizeIdentifier(tableName);

            var whereValidation = await securityService.ValidateWhereClauseAsync(whereClause);
            if (!whereValidation.IsValid)
            {
                return JsonSerializer.Serialize(new { error = whereValidation.ErrorMessage });
            }

            using var connection = databaseService.CreateConnection();
            await connection.OpenAsync();

            SqlTransaction? transaction = null;
            if (useTransaction)
            {
                transaction = connection.BeginTransaction();
            }

            try
            {
                // Count affected rows
                var countQuery = $"SELECT COUNT(*) FROM [{safeSchema}].[{safeTable}] WHERE {whereClause}";
                using var countCommand = new SqlCommand(countQuery, connection, transaction);
                var affectedRowsCount = (int)(await countCommand.ExecuteScalarAsync() ?? 0);

                if (affectedRowsCount > config.Security.MaxRowsPerDelete)
                {
                    return JsonSerializer.Serialize(new {
                        error = $"Delete would affect {affectedRowsCount} rows, which exceeds the maximum allowed ({config.Security.MaxRowsPerDelete})"
                    });
                }

                // Execute delete — no sample query, no returning deleted data
                var deleteQuery = $"DELETE FROM [{safeSchema}].[{safeTable}] WHERE {whereClause}";
                using var deleteCommand = new SqlCommand(deleteQuery, connection, transaction);
                deleteCommand.CommandTimeout = config.QuerySettings.TimeoutSeconds;

                var deletedRows = await deleteCommand.ExecuteNonQueryAsync();

                if (useTransaction)
                {
                    await transaction!.CommitAsync();
                }

                // Audit logging — log row count only, not WHERE clause or deleted data (PII risk)
                if (config.Security.AuditOperations && deletedRows > 0)
                {
                    await transactionService.LogOperationAsync(
                        "DELETE",
                        $"{safeSchema}.{safeTable}",
                        $"Deleted {deletedRows} records");
                }

                return JsonSerializer.Serialize(new
                {
                    success = true,
                    deletedRows = deletedRows,
                    warning = affectedRowsCount > 10 ? $"Deleted {deletedRows} rows. Consider backing up data before large deletions." : (string?)null
                }, new JsonSerializerOptions { WriteIndented = true });
            }
            catch (Exception)
            {
                if (useTransaction && transaction != null)
                {
                    await transaction.RollbackAsync();
                }
                throw;
            }
        }
        catch (SqlException)
        {
            return JsonSerializer.Serialize(new { error = "A database error occurred while deleting records" });
        }
        catch (Exception ex) when (ex is not SqlException)
        {
            return JsonSerializer.Serialize(new { error = "An unexpected error occurred while deleting records" });
        }
    }
}
