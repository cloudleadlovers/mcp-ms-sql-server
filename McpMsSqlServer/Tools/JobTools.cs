using System.ComponentModel;
using System.Text.Json;
using McpMsSqlServer.Services;
using Microsoft.Data.SqlClient;
using ModelContextProtocol.Server;

namespace McpMsSqlServer.Tools;

/// <summary>
/// SQL Server Agent jobs. Changes are limited to T-SQL jobs whose name starts with jobs.namePrefix
/// and that are owned by the MCP login; see JobSettings.
/// </summary>
[McpServerToolType]
public static class JobTools
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadJson = new() { PropertyNameCaseInsensitive = true };

    [McpServerTool]
    [Description("List SQL Server Agent jobs visible to this login, with last/next run and outcome")]
    public static Task<string> ListJobs(
        JobService jobService,
        [Description("Only jobs whose name starts with the configured prefix (default: true)")] bool onlyManaged = true)
        => Run(() => jobService.ListJobsAsync(onlyManaged));

    [McpServerTool]
    [Description("Get a SQL Server Agent job: steps with their T-SQL, schedules, targets, last and next run")]
    public static Task<string> GetJob(
        JobService jobService,
        [Description("Job name")] string jobName)
        => Run(() => jobService.GetJobAsync(jobName));

    [McpServerTool]
    [Description("Run history of a SQL Server Agent job: one entry per run, with each step's status and message")]
    public static Task<string> GetJobHistory(
        JobService jobService,
        [Description("Job name")] string jobName,
        [Description("How many recent runs to return (default 10, max 100)")] int maxRuns = 10)
        => Run(() => jobService.GetJobHistoryAsync(jobName, maxRuns));

    [McpServerTool]
    [Description("Check that a T-SQL command compiles in a database, without running it (SET NOEXEC ON, rolled back). " +
                 "Catches syntax errors and wrong columns of existing tables; missing tables/procedures only fail at run time.")]
    public static Task<string> ValidateTsql(
        JobService jobService,
        [Description("T-SQL to check. GO separators are allowed.")] string command,
        [Description("Database to compile in; must be in jobs.allowedDatabases (default: the first allowed)")] string? database = null)
        => Run(async () =>
        {
            jobService.EnsureEnabled();
            var (valid, message) = await jobService.CompileAsync(database ?? "", command);
            return new { success = true, valid, message };
        });

    [McpServerTool]
    [Description("Validate an existing job: has steps, a target server and a schedule, every T-SQL step compiles, " +
                 "and report last outcome and next run. Use after CreateJob and StartJob.")]
    public static Task<string> ValidateJob(
        JobService jobService,
        [Description("Job name")] string jobName)
        => Run(() => jobService.ValidateJobAsync(jobName));

    [McpServerTool]
    [Description("Create (install) a SQL Server Agent job with T-SQL steps and an optional schedule, owned by the MCP login. " +
                 "Every step is compiled first; if any fails nothing is created. The name must start with the configured prefix (e.g. mcp_). " +
                 "Use dryRun = true to only validate.")]
    public static Task<string> CreateJob(
        JobService jobService,
        [Description("Job name, starting with the configured prefix (e.g. mcp_)")] string jobName,
        [Description("JSON array of steps: [{\"name\":\"...\",\"database\":\"leadlovers\",\"command\":\"T-SQL\"," +
                     "\"onSuccess\":\"next|quit_success|quit_failure\",\"onFail\":\"quit_failure|next|quit_success\"," +
                     "\"retryAttempts\":0,\"retryIntervalMinutes\":0}]. database defaults to the first allowed one; " +
                     "onSuccess defaults to next (quit_success on the last step); onFail to quit_failure.")] string stepsJson,
        [Description("Optional JSON schedule: {\"type\":\"once|daily|weekly\",\"startTime\":\"HH:mm\"," +
                     "\"everyMinutes\":N | \"everyHours\":N,\"endTime\":\"HH:mm\",\"everyDays\":N (daily)," +
                     "\"daysOfWeek\":[\"mon\",\"fri\"] (weekly),\"startDate\":\"yyyy-MM-dd\" (required for once),\"endDate\":\"yyyy-MM-dd\",\"name\":\"...\"}. " +
                     "Omit for a job that only runs when started.")] string? scheduleJson = null,
        [Description("Job description")] string? description = null,
        [Description("Enable the job after creating it (default: false, so it does not run on schedule until enabled)")] bool enabled = false,
        [Description("If a job with this name exists (and belongs to the MCP), delete and recreate it (default: false)")] bool replaceIfExists = false,
        [Description("Only validate steps and schedule; create nothing (default: false)")] bool dryRun = false)
        => Run(async () =>
        {
            List<JobStepDefinition> steps;
            JobScheduleDefinition? schedule = null;
            try
            {
                steps = JsonSerializer.Deserialize<List<JobStepDefinition>>(stepsJson, ReadJson)
                        ?? throw new JobException("stepsJson is empty");
                if (!string.IsNullOrWhiteSpace(scheduleJson))
                    schedule = JsonSerializer.Deserialize<JobScheduleDefinition>(scheduleJson, ReadJson);
            }
            catch (JsonException ex)
            {
                throw new JobException($"Invalid JSON: {ex.Message}");
            }
            return await jobService.CreateJobAsync(jobName, description, steps, schedule, enabled, replaceIfExists, dryRun);
        });

    [McpServerTool]
    [Description("Enable or disable a job created by the MCP")]
    public static Task<string> SetJobEnabled(
        JobService jobService,
        [Description("Job name")] string jobName,
        [Description("true to enable, false to disable")] bool enabled)
        => Run(() => jobService.SetJobEnabledAsync(jobName, enabled));

    [McpServerTool]
    [Description("Start a job created by the MCP now. With waitSeconds > 0, waits for the run to finish and returns its outcome and step messages.")]
    public static Task<string> StartJob(
        JobService jobService,
        [Description("Job name")] string jobName,
        [Description("Seconds to wait for the run to finish (0 = don't wait; capped by jobs.maxWaitSeconds)")] int waitSeconds = 60)
        => Run(() => jobService.StartJobAsync(jobName, waitSeconds));

    [McpServerTool]
    [Description("Delete a job created by the MCP (requires jobs.allowDelete). Confirm with the user before calling.")]
    public static Task<string> DeleteJob(
        JobService jobService,
        [Description("Job name")] string jobName)
        => Run(() => jobService.DeleteJobAsync(jobName));

    /// <summary>
    /// Job errors come from msdb procedures (permission denied, Agent not running, job not found) and are
    /// what the caller needs to act on, so SQL error messages are returned, unlike in the table tools.
    /// </summary>
    private static async Task<string> Run(Func<Task<object>> action)
    {
        try
        {
            return JsonSerializer.Serialize(await action(), Json);
        }
        catch (JobException ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message }, Json);
        }
        catch (SqlException ex)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = ex.Message,
                sqlError = ex.Number,
                hint = Hint(ex.Number, ex.Message)
            }, Json);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = $"Unexpected error: {ex.GetType().Name}: {ex.Message}" }, Json);
        }
    }

    private static string? Hint(int number, string message)
    {
        if (number == 229 || number == 916 || message.Contains("permission", StringComparison.OrdinalIgnoreCase))
            return "The login needs a user in msdb and the SQLAgentUserRole role: USE msdb; CREATE USER [login] FOR LOGIN [login]; ALTER ROLE SQLAgentUserRole ADD MEMBER [login];";
        if (number == 22022 || message.Contains("SQLServerAgent is not currently running", StringComparison.OrdinalIgnoreCase))
            return "SQL Server Agent is not running on the server";
        if (number == 14262)
            return "Job not found, or not visible to this login (SQLAgentUserRole only sees its own jobs)";
        return null;
    }
}
