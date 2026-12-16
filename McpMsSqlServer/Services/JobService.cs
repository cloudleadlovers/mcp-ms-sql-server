using System.Data;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using McpMsSqlServer.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace McpMsSqlServer.Services;

public class JobStepDefinition
{
    public string Name { get; set; } = string.Empty;
    public string? Database { get; set; }
    public string Command { get; set; } = string.Empty;
    /// <summary>next | quit_success | quit_failure. Default: next, or quit_success on the last step.</summary>
    public string? OnSuccess { get; set; }
    /// <summary>next | quit_success | quit_failure. Default: quit_failure.</summary>
    public string? OnFail { get; set; }
    public int RetryAttempts { get; set; }
    public int RetryIntervalMinutes { get; set; }
}

public class JobScheduleDefinition
{
    public string? Name { get; set; }
    /// <summary>once | daily | weekly</summary>
    public string Type { get; set; } = "daily";
    /// <summary>Repeat every N minutes inside the day (daily/weekly).</summary>
    public int? EveryMinutes { get; set; }
    /// <summary>Repeat every N hours inside the day (daily/weekly).</summary>
    public int? EveryHours { get; set; }
    /// <summary>For daily: run every N days (default 1).</summary>
    public int? EveryDays { get; set; }
    /// <summary>For weekly: sun, mon, tue, wed, thu, fri, sat.</summary>
    public List<string>? DaysOfWeek { get; set; }
    /// <summary>HH:mm or HH:mm:ss. Time of the run, or start of the repeat window.</summary>
    public string? StartTime { get; set; }
    /// <summary>HH:mm or HH:mm:ss. End of the repeat window.</summary>
    public string? EndTime { get; set; }
    /// <summary>yyyy-MM-dd. For once: the date of the run. Otherwise: first day.</summary>
    public string? StartDate { get; set; }
    /// <summary>yyyy-MM-dd. Last day (optional).</summary>
    public string? EndDate { get; set; }
}

public class JobException : Exception
{
    public JobException(string message) : base(message) { }
}

/// <summary>
/// SQL Server Agent job management through the msdb stored procedures.
/// Every call is a parameterized stored procedure call; no SQL text is built from user input,
/// except job step commands, which are stored as data and compiled (never executed) on validation.
/// </summary>
public class JobService
{
    private const string Msdb = "msdb.dbo.";
    private static readonly Regex ValidationBreakers = new(
        @"\b(NOEXEC|PARSEONLY|FMTONLY)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GoSeparator = new(
        @"^\s*GO\s*(?:--.*)?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    private readonly ConfigService _configService;
    private readonly TransactionService _transactionService;
    private readonly ILogger<JobService> _logger;

    public JobService(ConfigService configService, TransactionService transactionService, ILogger<JobService> logger)
    {
        _configService = configService;
        _transactionService = transactionService;
        _logger = logger;
    }

    private DatabaseConfig Config => _configService.CurrentConfig;
    private JobSettings Settings => Config.Jobs;

    // ---------- guards ----------

    public void EnsureEnabled()
    {
        if (!Settings.Enabled)
            throw new JobException("Job management is disabled for this configuration (jobs.enabled = false)");
    }

    private void EnsureManagedName(string jobName)
    {
        if (string.IsNullOrWhiteSpace(jobName))
            throw new JobException("Job name cannot be empty");
        if (jobName.Length > 128)
            throw new JobException("Job name must have at most 128 characters");
        var prefix = Settings.NamePrefix ?? string.Empty;
        if (!jobName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new JobException($"Job name must start with '{prefix}'. This MCP only manages jobs with that prefix.");
    }

    public List<string> AllowedDatabases()
    {
        if (Settings.AllowedDatabases.Count > 0)
            return Settings.AllowedDatabases;
        var db = new SqlConnectionStringBuilder(Config.ConnectionString).InitialCatalog;
        return string.IsNullOrEmpty(db) ? new List<string>() : new List<string> { db };
    }

    private string ResolveDatabase(string? database)
    {
        var allowed = AllowedDatabases();
        if (allowed.Count == 0)
            throw new JobException("No database allowed for job steps: set jobs.allowedDatabases");
        if (string.IsNullOrWhiteSpace(database))
            return allowed[0];
        var match = allowed.FirstOrDefault(a => a.Equals(database.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw new JobException(
            $"Database '{database}' is not allowed for job steps. Allowed: {string.Join(", ", allowed)}");
    }

    /// <summary>Loads a job and checks it is one this MCP may change: right prefix and owned by the current login.</summary>
    private async Task<Dictionary<string, object?>> GetManagedJobAsync(SqlConnection connection, string jobName)
    {
        EnsureManagedName(jobName);
        var job = await FindJobAsync(connection, jobName)
            ?? throw new JobException($"Job '{jobName}' not found (or not visible to this login)");

        var owner = job.GetValueOrDefault("owner")?.ToString();
        var login = await CurrentLoginAsync(connection);
        if (!string.Equals(owner, login, StringComparison.OrdinalIgnoreCase))
            throw new JobException($"Job '{jobName}' is owned by '{owner}', not by '{login}'. This MCP only changes its own jobs.");
        return job;
    }

    // ---------- reads ----------

    public async Task<object> ListJobsAsync(bool onlyManaged)
    {
        using var connection = await OpenAsync();
        var jobs = (await ExecProcAsync(connection, "sp_help_job", new()))[0];
        var prefix = Settings.NamePrefix ?? string.Empty;
        var result = jobs
            .Where(j => !onlyManaged || (j.GetValueOrDefault("name")?.ToString() ?? "")
                .StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(j => new
            {
                name = j.GetValueOrDefault("name"),
                enabled = Convert.ToInt32(j.GetValueOrDefault("enabled") ?? 0) == 1,
                owner = j.GetValueOrDefault("owner"),
                description = j.GetValueOrDefault("description"),
                lastRunAt = AgentDateTime(j, "last_run_date", "last_run_time"),
                lastRunOutcome = RunStatus(j.GetValueOrDefault("last_run_outcome")),
                nextRunAt = AgentDateTime(j, "next_run_date", "next_run_time"),
                executing = Convert.ToInt32(j.GetValueOrDefault("current_execution_status") ?? 4) != 4,
                hasSchedule = Convert.ToInt32(j.GetValueOrDefault("has_schedule") ?? 0) > 0,
                hasTarget = Convert.ToInt32(j.GetValueOrDefault("has_target") ?? 0) > 0
            })
            .OrderBy(j => j.name?.ToString())
            .ToList();

        return new { success = true, count = result.Count, managedPrefix = prefix, jobs = result };
    }

    public async Task<object> GetJobAsync(string jobName)
    {
        using var connection = await OpenAsync();
        var sets = await ExecProcAsync(connection, "sp_help_job", new() { ["@job_name"] = jobName });
        if (sets.Count == 0 || sets[0].Count == 0)
            throw new JobException($"Job '{jobName}' not found (or not visible to this login)");

        var job = sets[0][0];
        var steps = sets.Count > 1 ? sets[1] : new();
        var schedules = sets.Count > 2 ? sets[2] : new();
        var targets = sets.Count > 3 ? sets[3] : new();

        return new
        {
            success = true,
            job = new
            {
                name = job.GetValueOrDefault("name"),
                enabled = Convert.ToInt32(job.GetValueOrDefault("enabled") ?? 0) == 1,
                owner = job.GetValueOrDefault("owner"),
                description = job.GetValueOrDefault("description"),
                category = job.GetValueOrDefault("category"),
                createdAt = job.GetValueOrDefault("date_created"),
                modifiedAt = job.GetValueOrDefault("date_modified"),
                lastRunAt = AgentDateTime(job, "last_run_date", "last_run_time"),
                lastRunOutcome = RunStatus(job.GetValueOrDefault("last_run_outcome")),
                nextRunAt = AgentDateTime(job, "next_run_date", "next_run_time"),
                executing = Convert.ToInt32(job.GetValueOrDefault("current_execution_status") ?? 4) != 4,
                managedByMcp = (job.GetValueOrDefault("name")?.ToString() ?? "")
                    .StartsWith(Settings.NamePrefix ?? "", StringComparison.OrdinalIgnoreCase)
            },
            steps = steps.Select(s => new
            {
                id = s.GetValueOrDefault("step_id"),
                name = s.GetValueOrDefault("step_name"),
                subsystem = s.GetValueOrDefault("subsystem"),
                database = s.GetValueOrDefault("database_name"),
                command = s.GetValueOrDefault("command"),
                onSuccess = s.GetValueOrDefault("on_success_action"),
                onFail = s.GetValueOrDefault("on_fail_action"),
                retryAttempts = s.GetValueOrDefault("retry_attempts"),
                retryIntervalMinutes = s.GetValueOrDefault("retry_interval"),
                lastRunAt = AgentDateTime(s, "last_run_date", "last_run_time"),
                // msdb reports 0 (failed) for steps that never ran
                lastRunOutcome = AgentDateTime(s, "last_run_date", "last_run_time") == null
                    ? null
                    : RunStatus(s.GetValueOrDefault("last_run_outcome"))
            }).ToList(),
            schedules = schedules.Select(s => new
            {
                name = s.GetValueOrDefault("schedule_name"),
                enabled = Convert.ToInt32(s.GetValueOrDefault("enabled") ?? 0) == 1,
                description = s.GetValueOrDefault("schedule_description"),
                nextRunAt = AgentDateTime(s, "next_run_date", "next_run_time")
            }).ToList(),
            targets = targets.Select(t => t.GetValueOrDefault("server_name")).ToList()
        };
    }

    public async Task<object> GetJobHistoryAsync(string jobName, int maxRuns)
    {
        using var connection = await OpenAsync();
        var rows = await HistoryAsync(connection, jobName);
        maxRuns = Math.Clamp(maxRuns <= 0 ? 10 : maxRuns, 1, 100);

        // step_id 0 is the job outcome row; the step rows of a run come right before it
        var outcomes = rows.Where(r => Convert.ToInt32(r["step_id"]) == 0)
            .OrderByDescending(r => Convert.ToInt64(r["instance_id"]))
            .Take(maxRuns)
            .ToList();

        var runs = outcomes.Select(o => DescribeRun(rows, o)).ToList();
        return new { success = true, job = jobName, runs };
    }

    // ---------- validation ----------

    public async Task<object> ValidateJobAsync(string jobName)
    {
        using var connection = await OpenAsync();
        var sets = await ExecProcAsync(connection, "sp_help_job", new() { ["@job_name"] = jobName });
        if (sets.Count == 0 || sets[0].Count == 0)
            throw new JobException($"Job '{jobName}' not found (or not visible to this login)");

        var job = sets[0][0];
        var steps = sets.Count > 1 ? sets[1] : new();
        var schedules = sets.Count > 2 ? sets[2] : new();
        var targets = sets.Count > 3 ? sets[3] : new();
        var problems = new List<string>();
        var warnings = new List<string>();

        if (Convert.ToInt32(job.GetValueOrDefault("enabled") ?? 0) != 1)
            warnings.Add("Job is disabled: it will not run on its schedule");
        if (targets.Count == 0)
            problems.Add("Job has no target server (sp_add_jobserver): the Agent will never run it");
        if (steps.Count == 0)
            problems.Add("Job has no steps");
        if (schedules.Count == 0)
            warnings.Add("Job has no schedule: it only runs when started manually");
        else if (!schedules.Any(s => Convert.ToInt32(s.GetValueOrDefault("enabled") ?? 0) == 1))
            warnings.Add("All schedules are disabled");

        var stepResults = new List<object>();
        foreach (var s in steps)
        {
            var subsystem = s.GetValueOrDefault("subsystem")?.ToString();
            var name = s.GetValueOrDefault("step_name")?.ToString();
            if (!string.Equals(subsystem, "TSQL", StringComparison.OrdinalIgnoreCase))
            {
                stepResults.Add(new { step = name, valid = (bool?)null, message = $"Subsystem {subsystem} not validated (only TSQL is)" });
                continue;
            }
            var check = await CompileAsync(s.GetValueOrDefault("database_name")?.ToString() ?? "", s.GetValueOrDefault("command")?.ToString() ?? "", restrictDatabase: false);
            if (!check.Valid) problems.Add($"Step '{name}' does not compile");
            stepResults.Add(new { step = name, valid = (bool?)check.Valid, message = check.Message });
        }

        var lastOutcome = RunStatus(job.GetValueOrDefault("last_run_outcome"));
        if (lastOutcome == "failed")
            warnings.Add("Last run failed: see GetJobHistory");

        return new
        {
            success = true,
            job = jobName,
            valid = problems.Count == 0,
            problems,
            warnings,
            steps = stepResults,
            lastRunAt = AgentDateTime(job, "last_run_date", "last_run_time"),
            lastRunOutcome = lastOutcome,
            nextRunAt = AgentDateTime(job, "next_run_date", "next_run_time")
        };
    }

    /// <summary>
    /// Compiles a T-SQL step command without running it: SET NOEXEC ON inside a transaction that is rolled back.
    /// Catches syntax errors and missing columns of existing tables; with deferred name resolution, missing tables
    /// and procedures are only found at run time.
    /// </summary>
    public async Task<(bool Valid, string Message)> CompileAsync(string database, string command, bool restrictDatabase = true)
    {
        if (string.IsNullOrWhiteSpace(command))
            return (false, "Command is empty");
        if (ValidationBreakers.IsMatch(command))
            return (false, "Command cannot contain NOEXEC, PARSEONLY or FMTONLY");

        var db = restrictDatabase ? ResolveDatabase(database) : database;

        using var connection = await OpenAsync();
        if (!string.IsNullOrEmpty(db))
            connection.ChangeDatabase(db);

        var errors = new List<string>();
        using var tran = connection.BeginTransaction();
        try
        {
            await RunAsync(connection, tran, "SET NOEXEC ON;");
            foreach (var batch in GoSeparator.Split(command).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                try
                {
                    await RunAsync(connection, tran, batch);
                }
                catch (SqlException ex)
                {
                    errors.AddRange(ex.Errors.Cast<SqlError>().Select(e => $"Line {e.LineNumber}: {e.Message}"));
                    if (tran.Connection == null) break; // the server rolled the transaction back: stop compiling
                }
            }
        }
        finally
        {
            try { await RunAsync(connection, tran, "SET NOEXEC OFF;"); } catch { /* best effort */ }
            try { if (tran.Connection != null) await tran.RollbackAsync(); } catch { /* already rolled back */ }
        }

        return errors.Count == 0
            ? (true, $"Compiles in database '{db}'")
            : (false, string.Join(" | ", errors.Distinct()));
    }

    // ---------- changes ----------

    public async Task<object> CreateJobAsync(string jobName, string? description, List<JobStepDefinition> steps,
        JobScheduleDefinition? schedule, bool enabled, bool replaceIfExists, bool dryRun)
    {
        EnsureEnabled();
        EnsureManagedName(jobName);

        if (steps.Count == 0)
            throw new JobException("A job needs at least one step");
        if (steps.Count > Settings.MaxSteps)
            throw new JobException($"A job can have at most {Settings.MaxSteps} steps (jobs.maxSteps)");

        // Resolve and validate everything before touching msdb
        var plannedSteps = new List<(JobStepDefinition Def, string Database, int OnSuccess, int OnFail)>();
        var validation = new List<object>();
        var invalid = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = $"step {i + 1}";
            var isLast = i == steps.Count - 1;
            var db = ResolveDatabase(s.Database);
            var onSuccess = StepAction(s.OnSuccess, isLast ? 1 : 3, isLast, $"steps[{i}].onSuccess");
            var onFail = StepAction(s.OnFail, 2, isLast, $"steps[{i}].onFail");
            if (s.RetryAttempts < 0 || s.RetryAttempts > 10) throw new JobException($"steps[{i}].retryAttempts must be 0..10");
            if (s.RetryIntervalMinutes < 0 || s.RetryIntervalMinutes > 60) throw new JobException($"steps[{i}].retryIntervalMinutes must be 0..60");

            var check = await CompileAsync(db, s.Command);
            invalid |= !check.Valid;
            validation.Add(new { step = s.Name, database = db, valid = check.Valid, message = check.Message });
            plannedSteps.Add((s, db, onSuccess, onFail));
        }

        var scheduleParams = schedule == null ? null : BuildSchedule(jobName, schedule);

        if (invalid)
            return new { success = false, error = "One or more steps do not compile. Nothing was created.", steps = validation };

        if (dryRun)
            return new
            {
                success = true,
                dryRun = true,
                message = "Validation passed. Nothing was created.",
                job = jobName,
                steps = validation,
                schedule = scheduleParams == null ? null : DescribeSchedule(schedule!)
            };

        using var connection = await OpenAsync();
        var existing = await FindJobAsync(connection, jobName);
        if (existing != null)
        {
            if (!replaceIfExists)
                throw new JobException($"Job '{jobName}' already exists. Use replaceIfExists = true to recreate it.");
            await GetManagedJobAsync(connection, jobName); // ownership check
            await ExecProcAsync(connection, "sp_delete_job", new() { ["@job_name"] = jobName, ["@delete_unused_schedule"] = 1 });
        }

        try
        {
            // created disabled; enabled only after everything is in place
            await ExecProcAsync(connection, "sp_add_job", new()
            {
                ["@job_name"] = jobName,
                ["@enabled"] = 0,
                ["@description"] = (object?)description ?? DBNull.Value
            });

            for (var i = 0; i < plannedSteps.Count; i++)
            {
                var (def, db, onSuccess, onFail) = plannedSteps[i];
                await ExecProcAsync(connection, "sp_add_jobstep", new()
                {
                    ["@job_name"] = jobName,
                    ["@step_id"] = i + 1,
                    ["@step_name"] = def.Name,
                    ["@subsystem"] = "TSQL",
                    ["@database_name"] = db,
                    ["@command"] = def.Command,
                    ["@on_success_action"] = onSuccess,
                    ["@on_fail_action"] = onFail,
                    ["@retry_attempts"] = def.RetryAttempts,
                    ["@retry_interval"] = def.RetryIntervalMinutes
                });
            }

            if (scheduleParams != null)
            {
                scheduleParams["@job_name"] = jobName;
                await ExecProcAsync(connection, "sp_add_jobschedule", scheduleParams);
            }

            await ExecProcAsync(connection, "sp_add_jobserver", new() { ["@job_name"] = jobName, ["@server_name"] = "(local)" });

            if (enabled)
                await ExecProcAsync(connection, "sp_update_job", new() { ["@job_name"] = jobName, ["@enabled"] = 1 });
        }
        catch
        {
            try { await ExecProcAsync(connection, "sp_delete_job", new() { ["@job_name"] = jobName, ["@delete_unused_schedule"] = 1 }); }
            catch (Exception cleanup) { _logger.LogError(cleanup, "Could not remove partially created job {Job}", jobName); }
            throw;
        }

        await AuditAsync(existing != null ? "JOB REPLACE" : "JOB CREATE", jobName, $"{plannedSteps.Count} step(s), schedule: {(schedule == null ? "none" : DescribeSchedule(schedule))}, enabled: {enabled}");

        return new
        {
            success = true,
            replaced = existing != null,
            job = jobName,
            enabled,
            steps = validation,
            schedule = schedule == null ? null : DescribeSchedule(schedule),
            next = "Use ValidateJob to check it and StartJob with waitSeconds to run it once and see the result"
        };
    }

    public async Task<object> SetJobEnabledAsync(string jobName, bool enabled)
    {
        EnsureEnabled();
        using var connection = await OpenAsync();
        await GetManagedJobAsync(connection, jobName);
        await ExecProcAsync(connection, "sp_update_job", new() { ["@job_name"] = jobName, ["@enabled"] = enabled ? 1 : 0 });
        await AuditAsync(enabled ? "JOB ENABLE" : "JOB DISABLE", jobName, "");
        return new { success = true, job = jobName, enabled };
    }

    public async Task<object> DeleteJobAsync(string jobName)
    {
        EnsureEnabled();
        if (!Settings.AllowDelete)
            throw new JobException("Deleting jobs is disabled for this configuration (jobs.allowDelete = false)");
        using var connection = await OpenAsync();
        await GetManagedJobAsync(connection, jobName);
        await ExecProcAsync(connection, "sp_delete_job", new() { ["@job_name"] = jobName, ["@delete_unused_schedule"] = 1 });
        await AuditAsync("JOB DELETE", jobName, "");
        return new { success = true, job = jobName, deleted = true };
    }

    public async Task<object> StartJobAsync(string jobName, int waitSeconds)
    {
        EnsureEnabled();
        waitSeconds = Math.Clamp(waitSeconds, 0, Math.Max(0, Settings.MaxWaitSeconds));

        using var connection = await OpenAsync();
        await GetManagedJobAsync(connection, jobName);

        var before = (await HistoryAsync(connection, jobName))
            .Select(r => Convert.ToInt64(r["instance_id"])).DefaultIfEmpty(0).Max();

        await ExecProcAsync(connection, "sp_start_job", new() { ["@job_name"] = jobName });
        await AuditAsync("JOB START", jobName, "");

        if (waitSeconds == 0)
            return new { success = true, job = jobName, started = true, message = "Job started. Use GetJobHistory to see the result." };

        var deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            var rows = await HistoryAsync(connection, jobName);
            var outcome = rows
                .Where(r => Convert.ToInt32(r["step_id"]) == 0 && Convert.ToInt64(r["instance_id"]) > before)
                .OrderByDescending(r => Convert.ToInt64(r["instance_id"]))
                .FirstOrDefault();
            if (outcome != null)
            {
                var run = DescribeRun(rows.Where(r => Convert.ToInt64(r["instance_id"]) > before).ToList(), outcome);
                return new { success = true, job = jobName, started = true, finished = true, run };
            }
        }

        return new { success = true, job = jobName, started = true, finished = false, message = $"Still running after {waitSeconds}s. Use GetJobHistory later." };
    }

    // ---------- helpers ----------

    private async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(Config.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task<string> CurrentLoginAsync(SqlConnection connection)
    {
        using var cmd = new SqlCommand("SELECT SUSER_SNAME()", connection);
        return (await cmd.ExecuteScalarAsync())?.ToString() ?? string.Empty;
    }

    private async Task<Dictionary<string, object?>?> FindJobAsync(SqlConnection connection, string jobName)
    {
        try
        {
            var sets = await ExecProcAsync(connection, "sp_help_job",
                new() { ["@job_name"] = jobName, ["@job_aspect"] = "JOB" });
            return sets.Count > 0 && sets[0].Count > 0 ? sets[0][0] : null;
        }
        catch (SqlException ex) when (ex.Number == 14262) // "The specified @job_name ('x') does not exist."
        {
            return null;
        }
    }

    private async Task<List<Dictionary<string, object?>>> HistoryAsync(SqlConnection connection, string jobName)
    {
        try
        {
            var sets = await ExecProcAsync(connection, "sp_help_jobhistory",
                new() { ["@job_name"] = jobName, ["@mode"] = "FULL" });
            return sets.Count > 0 ? sets[0] : new();
        }
        catch (SqlException ex) when (ex.Number == 14262)
        {
            throw new JobException($"Job '{jobName}' not found (or not visible to this login)");
        }
    }

    private async Task<List<List<Dictionary<string, object?>>>> ExecProcAsync(
        SqlConnection connection, string procedure, Dictionary<string, object?> parameters)
    {
        using var cmd = new SqlCommand(Msdb + procedure, connection)
        {
            CommandType = CommandType.StoredProcedure,
            CommandTimeout = Math.Max(Config.QuerySettings.TimeoutSeconds, 30)
        };
        foreach (var (key, value) in parameters)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);

        var sets = new List<List<Dictionary<string, object?>>>();
        using var reader = await cmd.ExecuteReaderAsync();
        do
        {
            if (reader.FieldCount == 0) continue;
            var rows = new List<Dictionary<string, object?>>();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            sets.Add(rows);
        } while (await reader.NextResultAsync());
        return sets;
    }

    private async Task RunAsync(SqlConnection connection, SqlTransaction tran, string sql)
    {
        using var cmd = new SqlCommand(sql, connection, tran) { CommandTimeout = Config.QuerySettings.TimeoutSeconds };
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task AuditAsync(string operation, string jobName, string details)
    {
        if (Config.Security.AuditOperations)
            await _transactionService.LogOperationAsync(operation, $"msdb job {jobName}", details);
    }

    /// <summary>1 quit with success, 2 quit with failure, 3 go to next step.</summary>
    private static int StepAction(string? value, int defaultAction, bool isLast, string field)
    {
        var action = (value ?? "").Trim().ToLowerInvariant() switch
        {
            "" => defaultAction,
            "next" => 3,
            "quit_success" => 1,
            "quit_failure" => 2,
            _ => throw new JobException($"{field} must be next, quit_success or quit_failure")
        };
        if (action == 3 && isLast)
            throw new JobException($"{field}: the last step cannot go to 'next'");
        return action;
    }

    private static readonly Dictionary<string, int> DayBits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sun"] = 1, ["mon"] = 2, ["tue"] = 4, ["wed"] = 8, ["thu"] = 16, ["fri"] = 32, ["sat"] = 64
    };

    private static Dictionary<string, object?> BuildSchedule(string jobName, JobScheduleDefinition s)
    {
        var p = new Dictionary<string, object?>
        {
            ["@name"] = string.IsNullOrWhiteSpace(s.Name) ? $"{jobName} schedule" : s.Name,
            ["@enabled"] = 1,
            ["@active_start_time"] = ParseTime(s.StartTime, "schedule.startTime") ?? 0
        };
        if (s.EndTime != null) p["@active_end_time"] = ParseTime(s.EndTime, "schedule.endTime");
        if (s.StartDate != null) p["@active_start_date"] = ParseDate(s.StartDate, "schedule.startDate");
        if (s.EndDate != null) p["@active_end_date"] = ParseDate(s.EndDate, "schedule.endDate");

        switch ((s.Type ?? "").Trim().ToLowerInvariant())
        {
            case "once":
                if (s.StartDate == null) throw new JobException("schedule.startDate is required for type 'once'");
                p["@freq_type"] = 1;
                p["@freq_interval"] = 0;
                return p;
            case "daily":
                p["@freq_type"] = 4;
                var everyDays = s.EveryDays ?? 1;
                if (everyDays < 1 || everyDays > 100) throw new JobException("schedule.everyDays must be 1..100");
                p["@freq_interval"] = everyDays;
                break;
            case "weekly":
                if (s.DaysOfWeek == null || s.DaysOfWeek.Count == 0)
                    throw new JobException("schedule.daysOfWeek is required for type 'weekly' (sun, mon, tue, wed, thu, fri, sat)");
                var mask = 0;
                foreach (var d in s.DaysOfWeek)
                {
                    var key = d.Trim().Length >= 3 ? d.Trim()[..3] : d.Trim();
                    if (!DayBits.TryGetValue(key, out var bit))
                        throw new JobException($"schedule.daysOfWeek: '{d}' is not a day (sun, mon, tue, wed, thu, fri, sat)");
                    mask |= bit;
                }
                p["@freq_type"] = 8;
                p["@freq_interval"] = mask;
                p["@freq_recurrence_factor"] = 1;
                break;
            default:
                throw new JobException("schedule.type must be once, daily or weekly");
        }

        if (s.EveryMinutes != null && s.EveryHours != null)
            throw new JobException("Use schedule.everyMinutes or schedule.everyHours, not both");
        if (s.EveryMinutes != null)
        {
            if (s.EveryMinutes < 1 || s.EveryMinutes > 1439) throw new JobException("schedule.everyMinutes must be 1..1439");
            p["@freq_subday_type"] = 4;
            p["@freq_subday_interval"] = s.EveryMinutes;
        }
        else if (s.EveryHours != null)
        {
            if (s.EveryHours < 1 || s.EveryHours > 23) throw new JobException("schedule.everyHours must be 1..23");
            p["@freq_subday_type"] = 8;
            p["@freq_subday_interval"] = s.EveryHours;
        }
        else
        {
            p["@freq_subday_type"] = 1; // once, at active_start_time
            p["@freq_subday_interval"] = 0;
        }
        return p;
    }

    private static string DescribeSchedule(JobScheduleDefinition s)
    {
        var at = s.StartTime ?? "00:00";
        var repeat = s.EveryMinutes != null ? $"every {s.EveryMinutes} min from {at}{(s.EndTime != null ? $" to {s.EndTime}" : "")}"
            : s.EveryHours != null ? $"every {s.EveryHours} h from {at}{(s.EndTime != null ? $" to {s.EndTime}" : "")}"
            : $"at {at}";
        return (s.Type ?? "").ToLowerInvariant() switch
        {
            "once" => $"once on {s.StartDate} at {at}",
            "weekly" => $"weekly on {string.Join(", ", s.DaysOfWeek ?? new())}, {repeat}",
            _ => $"{((s.EveryDays ?? 1) == 1 ? "daily" : $"every {s.EveryDays} days")}, {repeat}"
        };
    }

    private static int? ParseTime(string? value, string field)
    {
        if (value == null) return null;
        if (!TimeSpan.TryParseExact(value.Trim(), new[] { @"hh\:mm", @"hh\:mm\:ss", @"h\:mm" }, CultureInfo.InvariantCulture, out var t)
            || t.TotalHours >= 24)
            throw new JobException($"{field} must be HH:mm or HH:mm:ss");
        return t.Hours * 10000 + t.Minutes * 100 + t.Seconds;
    }

    private static int ParseDate(string value, string field)
    {
        if (!DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new JobException($"{field} must be yyyy-MM-dd");
        return d.Year * 10000 + d.Month * 100 + d.Day;
    }

    private static string? AgentDateTime(Dictionary<string, object?> row, string dateKey, string timeKey)
    {
        var date = Convert.ToInt32(row.GetValueOrDefault(dateKey) ?? 0);
        if (date <= 0) return null;
        var time = Convert.ToInt32(row.GetValueOrDefault(timeKey) ?? 0);
        return $"{date / 10000:D4}-{date / 100 % 100:D2}-{date % 100:D2} {time / 10000:D2}:{time / 100 % 100:D2}:{time % 100:D2}";
    }

    /// <summary>run_duration is HHMMSS as an int.</summary>
    private static int DurationSeconds(object? value)
    {
        var d = Convert.ToInt32(value ?? 0);
        return d / 10000 * 3600 + d / 100 % 100 * 60 + d % 100;
    }

    private static string? RunStatus(object? value) => value == null ? null : Convert.ToInt32(value) switch
    {
        0 => "failed",
        1 => "succeeded",
        2 => "retry",
        3 => "canceled",
        4 => "in progress",
        5 => "unknown",
        _ => value.ToString()
    };

    /// <summary>A run = the job outcome row (step 0) plus the step rows logged since the previous outcome row.</summary>
    private static object DescribeRun(List<Dictionary<string, object?>> rows, Dictionary<string, object?> outcome)
    {
        var outcomeId = Convert.ToInt64(outcome["instance_id"]);
        var previousOutcomeId = rows
            .Where(r => Convert.ToInt32(r["step_id"]) == 0 && Convert.ToInt64(r["instance_id"]) < outcomeId)
            .Select(r => Convert.ToInt64(r["instance_id"]))
            .DefaultIfEmpty(0).Max();

        var steps = rows
            .Where(r => Convert.ToInt32(r["step_id"]) > 0
                        && Convert.ToInt64(r["instance_id"]) > previousOutcomeId
                        && Convert.ToInt64(r["instance_id"]) < outcomeId)
            .OrderBy(r => Convert.ToInt64(r["instance_id"]))
            .Select(r => new
            {
                id = r.GetValueOrDefault("step_id"),
                name = r.GetValueOrDefault("step_name"),
                status = RunStatus(r.GetValueOrDefault("run_status")),
                startedAt = AgentDateTime(r, "run_date", "run_time"),
                durationSeconds = DurationSeconds(r.GetValueOrDefault("run_duration")),
                message = r.GetValueOrDefault("message")
            })
            .ToList();

        return new
        {
            status = RunStatus(outcome.GetValueOrDefault("run_status")),
            startedAt = AgentDateTime(outcome, "run_date", "run_time"),
            durationSeconds = DurationSeconds(outcome.GetValueOrDefault("run_duration")),
            message = outcome.GetValueOrDefault("message"),
            steps
        };
    }
}
