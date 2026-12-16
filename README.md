# MCP Microsoft SQL Server

A configurable **Model Context Protocol (MCP) server** for Microsoft SQL Server integration with Claude Code and other MCP clients. Enables AI assistants to securely interact with SQL Server databases through project-based configurations with full read/write capabilities.

## 🌟 Features

### 🔧 **Project-Based Configuration**
- **Multiple database connections** - Switch between different projects and databases
- **Schema-specific access** - Restrict access to specific schemas per project
- **Configurable permissions** - Fine-grained control over read/write/delete operations
- **Environment-based setup** - Different configurations for dev, staging, and production

### 🛡️ **Security & Safety**
- **Transaction management** - Automatic rollback on errors for write operations
- **Query validation** - Prevent SQL injection and validate all operations
- **WHERE clause enforcement** - Mandatory WHERE clauses for UPDATE/DELETE operations
- **Row limit restrictions** - Configurable limits to prevent accidental mass operations
- **Audit logging** - Track all database operations for accountability

### 🔍 **Database Operations**
- **Read Operations**: SELECT queries with pagination and filtering
- **Write Operations**: INSERT, UPDATE, DELETE with transaction safety
- **Schema Exploration**: Browse tables, columns, relationships, and indexes
- **Table Management**: Get metadata, statistics, and sample data
- **Configuration Management**: Switch between project configurations dynamically

### 🚀 **AI Integration**
- **Claude Desktop integration** - Seamless setup with Claude Desktop app
- **MCP protocol compliance** - Works with any MCP-compatible client
- **Natural language interface** - Interact with databases using plain English
- **Error handling** - Clear, actionable error messages for AI and humans

## 📋 Prerequisites

- **.NET 9.0 or later**
- **Microsoft SQL Server** (any supported version)
- **Claude Desktop** (for Claude integration)
- **Appropriate database permissions** for the operations you want to perform

## 🚀 Quick Start

### 1. Installation

```bash
# Clone the repository
git clone https://github.com/yourusername/mcp-ms-sql-server.git
cd mcp-ms-sql-server

# Build the project
dotnet build -c Release
```

### 2. Create Project Configuration

Create a configuration file for your project in the `Configurations/` directory:

```json
// Configurations/my-project.json
{
  "name": "My E-Commerce Project",
  "connectionString": "Server=localhost;Database=ECommerceDB;Integrated Security=true;",
  "allowedSchema": "dbo",
  "permissions": {
    "allowRead": true,
    "allowWrite": true,
    "allowDelete": false
  },
  "security": {
    "requireWhereClause": true,
    "maxRowsPerQuery": 1000,
    "auditOperations": true
  }
}
```

### 3. Configure Claude Desktop

Add to your Claude Desktop configuration:

**Windows**: `%APPDATA%\Claude\claude_desktop_config.json`
**macOS**: `~/Library/Application Support/Claude/claude_desktop_config.json`

```json
{
  "mcpServers": {
    "sql-server": {
      "type": "stdio",
      "command": "C:\\Git\\mcp-ms-sql-server\\McpMsSqlServer\\bin\\Release\\net9.0\\McpMsSqlServer.exe",
      "env": {
        "MCP_CONFIG_NAME": "my-project"
      }
    }
  }
}
```

**Note**: First build the project with `dotnet build -c Release` to create the executable.

The connection string is not stored in the configuration file: the file references an environment variable that the MCP process must receive (see [Connection String Security](#connection-string-security)).

### 4. Start Using

In Claude Desktop, you can now ask:
- "Show me all tables in the database"
- "Insert a new customer with name 'John Doe' and email 'john@example.com'"
- "What are the top 10 products by sales?"
- "Update the price of product with ID 123 to $29.99"

## 📖 Configuration Guide

### Project Configuration Structure

```json
{
  "name": "Project Display Name",
  "connectionString": "Your SQL Server connection string",
  "allowedSchema": "schema_name",
  "permissions": {
    "allowRead": true,
    "allowWrite": true,
    "allowDelete": false,
    "allowSchemaChanges": false
  },
  "security": {
    "requireWhereClause": true,
    "maxRowsPerQuery": 1000,
    "maxRowsPerUpdate": 100,
    "maxRowsPerDelete": 10,
    "auditOperations": true
  },
  "querySettings": {
    "timeoutSeconds": 30,
    "enableQueryPlan": false,
    "allowJoins": true,
    "allowSubqueries": true
  },
  "restrictedTables": ["sensitive_table", "audit_log"],
  "allowedOperations": ["SELECT", "INSERT", "UPDATE", "DELETE"]
}
```

### Example Configurations

<details>
<summary><strong>Development Environment</strong></summary>

```json
{
  "name": "Development Database",
  "connectionString": "Server=dev-server;Database=DevDB;Integrated Security=true;",
  "allowedSchema": "dbo",
  "permissions": {
    "allowRead": true,
    "allowWrite": true,
    "allowDelete": true,
    "allowSchemaChanges": true
  },
  "security": {
    "requireWhereClause": false,
    "maxRowsPerQuery": 5000,
    "auditOperations": false
  }
}
```
</details>

<details>
<summary><strong>Production Environment</strong></summary>

```json
{
  "name": "Production Database",
  "connectionString": "Server=prod-server;Database=ProdDB;User Id=app_user;Password=secure_password;",
  "allowedSchema": "app",
  "permissions": {
    "allowRead": true,
    "allowWrite": true,
    "allowDelete": false,
    "allowSchemaChanges": false
  },
  "security": {
    "requireWhereClause": true,
    "maxRowsPerQuery": 100,
    "maxRowsPerUpdate": 10,
    "auditOperations": true
  },
  "restrictedTables": ["user_passwords", "payment_info"]
}
```
</details>

## 🛠️ Available Tools

### Configuration Management (4 tools)
- **ListConfigurations** - Show all available project configurations
- **SwitchConfiguration** - Switch to a different project configuration
- **GetCurrentConfiguration** - View current configuration details
- **TestConnection** - Test database connectivity

### Core Database Operations (6 tools)
- **ExecuteQuery** - Run SELECT queries within allowed schema
- **GetSchemaInfo** - Explore database structure and objects
- **GetTableInfo** - Get table metadata and sample data
- **InsertRecords** - Insert new records with transaction support
- **UpdateRecords** - Update existing records (requires WHERE clause)
- **DeleteRecords** - Delete records (requires WHERE clause)

### Advanced Features (6 tools)
- **BuildQuery** - Generate SQL queries from natural language
- **AnalyzeQueryPerformance** - Analyze query execution plans
- **GetDatabasePerformanceStats** - Database performance metrics
- **DiscoverData** - Search tables/columns by patterns
- **AnalyzeTableRelationships** - Find table relationships
- **ProfileDataQuality** - Analyze data quality and statistics

### SQL Server Agent Jobs (9 tools)
Off by default; turned on per configuration with the `jobs` section (see below).
- **ListJobs** - List jobs visible to the login, with last/next run and outcome
- **GetJob** - Steps (with their T-SQL), schedules, targets, last and next run
- **GetJobHistory** - Recent runs, with each step's status and message
- **ValidateTsql** - Check that T-SQL compiles in an allowed database, without running it
- **ValidateJob** - Check a job has steps, a target server and a schedule, and that every T-SQL step compiles
- **CreateJob** - Create (install) a job with T-SQL steps and an optional schedule; `dryRun` only validates; `replaceIfExists` recreates
- **SetJobEnabled** - Enable or disable a job
- **StartJob** - Run a job now; with `waitSeconds` it waits and returns the outcome
- **DeleteJob** - Delete a job (requires `jobs.allowDelete`)

#### Configuration

```json
"jobs": {
  "enabled": true,
  "namePrefix": "mcp_",
  "allowedDatabases": ["leadlovers"],
  "allowDelete": true,
  "maxSteps": 20,
  "maxWaitSeconds": 300
}
```

Guardrails:
- The MCP only creates, changes, starts or deletes jobs whose name starts with `namePrefix` **and** that are owned by the login of the connection string. Jobs are always created with that login as owner.
- Steps are always T-SQL (no CmdExec or PowerShell, which would run as the Agent service account) and may only run in `allowedDatabases` (empty = the connection string's database).
- Every step is compiled with `SET NOEXEC ON` inside a rolled-back transaction before the job is created; if one fails, nothing is created. Missing tables and procedures are only caught at run time (deferred name resolution), so run the job once with `StartJob` and check it with `ValidateJob`.
- Jobs are created disabled unless `enabled = true` is passed.
- A job's steps run with the permissions of its owner, so a job can do anything the MCP login can, without the row limits and WHERE checks of the table tools.

#### SQL Server permissions

The login needs a user in `msdb` with the `SQLAgentUserRole` role (do **not** make it `sysadmin` or `SQLAgentOperatorRole`), and SQL Server Agent must be running:

```sql
USE msdb;
CREATE USER [mcp] FOR LOGIN [mcp];
ALTER ROLE SQLAgentUserRole ADD MEMBER [mcp];
-- optional, to see every job on the server (read-only):
ALTER ROLE SQLAgentReaderRole ADD MEMBER [mcp];
```

## 🔒 Security Considerations

### Best Practices

- **Use dedicated database users** with minimal required permissions
- **Enable audit logging** for production environments
- **Set appropriate row limits** to prevent accidental mass operations
- **Restrict sensitive tables** using the `restrictedTables` configuration
- **Use WHERE clause requirements** for UPDATE/DELETE operations
- **Regular security reviews** of configurations and permissions

### Connection String Security

Never commit a real connection string or password. Every file in `Configurations/` uses a `${VAR}` placeholder that is replaced with the environment variable of the same name when the server starts. If the variable is not set, that configuration is skipped with a warning on stderr, and the server will not reach the intended database.

| Configuration | Environment variable |
|---|---|
| `project.json` | `MCP_PROJECT_CONNECTION_STRING` |
| `default.json` | `MCP_DEFAULT_CONNECTION_STRING` |
| `analytics.json` | `MCP_ANALYTICS_CONNECTION_STRING` |
| `project1.json` | `MCP_PROJECT1_CONNECTION_STRING` |
| `trading.json` | `MCP_TRADING_CONNECTION_STRING` |

A placeholder can also replace only part of the string:

```json
{
  "connectionString": "Server=myserver;Database=mydb;User Id=myuser;Password=${DB_PASSWORD};"
}
```

On macOS, keep the value in the login Keychain instead of a plain-text MCP config file. `-w` as the last argument prompts for the value, so it stays out of the shell history:

```bash
security add-generic-password -a mcp -s mcp-project-connection-string -w
```

Then start the server through `/bin/sh`, which reads the Keychain item and fails if it is missing:

```json
{
  "mcpServers": {
    "sql-server": {
      "type": "stdio",
      "command": "/bin/sh",
      "args": [
        "-c",
        "set -e; MCP_PROJECT_CONNECTION_STRING=$(security find-generic-password -s mcp-project-connection-string -w); export MCP_PROJECT_CONNECTION_STRING; exec /path/to/McpMsSqlServer/bin/Release/net10.0/McpMsSqlServer"
      ],
      "env": {
        "MCP_CONFIG_NAME": "project"
      }
    }
  }
}
```

To rotate the password, update the Keychain item (`security add-generic-password -U -a mcp -s mcp-project-connection-string -w`) and restart the MCP server.

## 🤝 Contributing

We welcome contributions! Please see our [Contributing Guide](CONTRIBUTING.md) for details.

### Development Setup

```bash
# Clone the repo
git clone https://github.com/yourusername/mcp-ms-sql-server.git
cd mcp-ms-sql-server

# Install dependencies
dotnet restore

# Run tests
dotnet test

# Build and test
dotnet build -c Release
```

## 📚 Documentation

- [Configuration Guide](docs/configuration-guide.md)
- [Claude Desktop Setup](docs/claude-desktop-setup.md)
- [Security Best Practices](docs/security-guide.md)
- [API Reference](docs/api-reference.md)
- [Troubleshooting](docs/troubleshooting.md)

## 🐛 Troubleshooting

### Common Issues

**Connection Failed**
```bash
# Test your connection string
dotnet run -- --test-connection --config your-project
```

**Permission Denied**
- Check your database user permissions
- Verify the `allowedSchema` configuration
- Ensure the user has access to the specified schema

**Configuration Not Found**
- Verify the configuration file exists in `Configurations/`
- Check the `MCP_CONFIG_NAME` environment variable
- Ensure the JSON syntax is valid

## 📄 License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

## 🌟 Acknowledgments

- [Model Context Protocol](https://modelcontextprotocol.io/) by Anthropic
- [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) by Microsoft and Anthropic
- The open-source community for inspiration and feedback

## 📞 Support

- **Issues**: [GitHub Issues](https://github.com/yourusername/mcp-ms-sql-server/issues)
- **Discussions**: [GitHub Discussions](https://github.com/yourusername/mcp-ms-sql-server/discussions)
- **Documentation**: [Wiki](https://github.com/yourusername/mcp-ms-sql-server/wiki)

---

**Made with ❤️ for the MCP and AI development community**
