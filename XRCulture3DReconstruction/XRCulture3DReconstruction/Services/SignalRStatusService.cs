using Microsoft.AspNetCore.SignalR;
using Newtonsoft.Json;
using Serilog.Core;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using System.Xml.Serialization;
using XRCulture3DReconstruction.Hubs;
using XRCulture3DReconstruction.Workflows;

namespace XRCulture3DReconstruction.Services
{
    public record TaskStatus(
        string UserName,
        string TaskId,
        string SignalRGroupName,
        string Workflow,
        string Model,
        string Status = "Pending",
        string Error = "",
        int Progress = 0,
        string ViewUrl = "",
        string DownloadUrl = "",
        DateTime LastUpdated = default)
    {
        public TaskStatus() : this(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty) { }
    }

    public interface ISignalRStatusService
    {
        Task AddTask(string userName, string taskId, string signalRGroupName, string workflow, string model, string status);
        Task<bool> TryAddTask(string userName, string taskId, string signalRGroupName, string workflow, string model, string status);
        Task UpdateTask(string taskId, string status);
        Task CompleteTask(string taskId, string error, string viewUrl, string downloadUrl);
        Task RemoveTask(string taskId);
        Task<ICollection<TaskStatus>> GetTasks();
        Task<TaskStatus?> GetTask(string taskId);
        Task<IList<TaskStatus>> GetRunningTasks(string? userName = null);
        Task<int> GetActiveConnectionsCount(string signalRGroupName);
        Task SendStatusUpdate(string signalRGroupName, string message);
        Task SendStatusUpdate(string signalRGroupName, string message, object data);
    }

    public class SignalRStatusService : ISignalRStatusService, IDisposable
    {
        private const string PendingStatus = "Pending";
        public const int MaxTasksPerUser = 1;
        public const int MaxTasks = 4;

        private bool IsBusy(string userName) =>
            RunningTasks(userName).Count() >= MaxTasksPerUser || RunningTasks().Count() >= MaxTasks;
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

        private static readonly HashSet<string> TerminalStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Completed", "Failed", "Cancelled", "Error"
        };

        private static readonly HashSet<string> RunningStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Running", "Processing", "Uploading"
        };

        private readonly IConfiguration _configuration;
        private readonly IHubContext<StatusHub> _hubContext;
        private readonly IConnectionStateService _connectionState;
        private readonly TaskLoggerFactory _loggerFactory;
        private readonly ISignalRLoggerService _signalRLogger;
        private readonly ConcurrentDictionary<string, TaskStatus> _tasks = new();
        private readonly CancellationTokenSource _cts = new();

        public SignalRStatusService(
            IConfiguration configuration,
            IHubContext<StatusHub> hubContext,
            IConnectionStateService connectionState,
            TaskLoggerFactory loggerFactory,
            ISignalRLoggerService signalRLogger)
        {
            _configuration = configuration;
            _hubContext = hubContext;
            _connectionState = connectionState;
            _loggerFactory = loggerFactory;
            _signalRLogger = signalRLogger;

            LoadTasks();

            _ = Task.Run(() => ProcessQueueAsync(_cts.Token));
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
        }

        #region Configuration

        private static string StorageSection =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "FileStorageLinux" : "FileStorage";

        private string TasksDir => _configuration[$"{StorageSection}:TasksDir"]!;
        private string RootModelsDir => _configuration[$"{StorageSection}:ModelsDir"]!;

        #endregion

        #region Task state

        private static bool IsRunning(TaskStatus task) =>
            !string.IsNullOrEmpty(task.Status) && RunningStatuses.Contains(task.Status);

        private IEnumerable<TaskStatus> RunningTasks(string? userName = null) =>
            _tasks.Values.Where(t => IsRunning(t) && IsOwnedBy(t, userName));

        private static bool IsOwnedBy(TaskStatus task, string? userName) =>
            userName is null || string.Equals(task.UserName, userName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Atomically replaces a task. Returns the new value, or null when <paramref name="mutate"/> returns null (no change).
        /// </summary>
        private TaskStatus? Mutate(string taskId, Func<TaskStatus, TaskStatus?> mutate)
        {
            while (true)
            {
                if (!_tasks.TryGetValue(taskId, out var existing))
                {
                    throw new InvalidOperationException($"Task with ID '{taskId}' not found.");
                }

                var updated = mutate(existing);
                if (updated is null || _tasks.TryUpdate(taskId, updated, existing))
                {
                    return updated;
                }
            }
        }

        private readonly object _admissionLock = new();

        /// <summary>
        /// Atomically checks the task limits and registers the task. Returns false when a limit is reached.
        /// </summary>
        public async Task<bool> TryAddTask(string userName, string taskId, string signalRGroupName, string workflow, string model, string status)
        {
            ArgumentException.ThrowIfNullOrEmpty(userName);
            ArgumentException.ThrowIfNullOrEmpty(taskId);
            ArgumentException.ThrowIfNullOrEmpty(signalRGroupName);
            ArgumentException.ThrowIfNullOrEmpty(model);
            ArgumentException.ThrowIfNullOrEmpty(status);

            var newTask = new TaskStatus(
                UserName: userName,
                TaskId: taskId,
                SignalRGroupName: signalRGroupName,
                Workflow: workflow,
                Model: model,
                Status: status,
                LastUpdated: DateTime.UtcNow);

            lock (_admissionLock)
            {
                if (IsBusy(userName))
                {
                    return false;
                }

                if (!_tasks.TryAdd(taskId, newTask))
                {
                    throw new InvalidOperationException($"Task with ID '{taskId}' already exists.");
                }
            }

            await SendTaskStatusUpdate(newTask);

            return true;
        }

        public async Task AddTask(string userName, string taskId, string signalRGroupName, string workflow, string model, string status)
        {
            ArgumentException.ThrowIfNullOrEmpty(userName);
            ArgumentException.ThrowIfNullOrEmpty(taskId);
            ArgumentException.ThrowIfNullOrEmpty(signalRGroupName);
            ArgumentException.ThrowIfNullOrEmpty(model);
            ArgumentException.ThrowIfNullOrEmpty(status);

            var newTask = new TaskStatus(
                UserName: userName,
                TaskId: taskId,
                SignalRGroupName: signalRGroupName,
                Workflow: workflow,
                Model: model,
                Status: status,
                LastUpdated: DateTime.UtcNow);

            if (!_tasks.TryAdd(taskId, newTask))
            {
                throw new InvalidOperationException($"Task with ID '{taskId}' already exists.");
            }

            await SendTaskStatusUpdate(newTask);
        }

        public async Task UpdateTask(string taskId, string status)
        {
            ArgumentException.ThrowIfNullOrEmpty(taskId);

            var updated = Mutate(taskId, t => t with { Status = status, LastUpdated = DateTime.UtcNow });
            if (updated != null)
            {
                await SendTaskStatusUpdate(updated);
            }
        }

        public async Task CompleteTask(string taskId, string error, string viewUrl, string downloadUrl)
        {
            ArgumentException.ThrowIfNullOrEmpty(taskId);

            try
            {
                var succeeded = string.IsNullOrEmpty(error);
                var updated = Mutate(taskId, t => TerminalStatuses.Contains(t.Status)
                    ? null // already in a terminal state
                    : t with
                    {
                        Status = succeeded ? "Completed" : "Error",
                        Error = error ?? string.Empty,
                        ViewUrl = viewUrl ?? string.Empty,
                        DownloadUrl = downloadUrl ?? string.Empty,
                        Progress = succeeded ? 100 : t.Progress,
                        LastUpdated = DateTime.UtcNow
                    });

                if (updated != null)
                {
                    SaveTask(updated);
                    await SendTaskStatusUpdate(updated);
                }
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw new InvalidOperationException($"Failed to complete task '{taskId}': {ex.Message}", ex);
            }
        }

        public async Task RemoveTask(string taskId)
        {
            ArgumentException.ThrowIfNullOrEmpty(taskId);

            if (_tasks.TryRemove(taskId, out var removed))
            {
                var statusJson = JsonConvert.SerializeObject(new
                {
                    status = _tasks.IsEmpty ? "idle" : "busy",
                    tasks = _tasks
                }, Formatting.Indented);

                await SendStatusUpdate(removed.SignalRGroupName, statusJson);
            }
        }

        public Task<ICollection<TaskStatus>> GetTasks() =>
            Task.FromResult<ICollection<TaskStatus>>(_tasks.Values.ToList());

        public Task<TaskStatus?> GetTask(string taskId)
        {
            ArgumentException.ThrowIfNullOrEmpty(taskId);

            _tasks.TryGetValue(taskId, out var task);
            return Task.FromResult(task);
        }

        /// <param name="userName">Only tasks of this user. Null returns the tasks of all users (admin).</param>
        public Task<IList<TaskStatus>> GetRunningTasks(string? userName = null) =>
            Task.FromResult<IList<TaskStatus>>(RunningTasks(userName).ToList());

        #endregion

        #region Persistence

        private void SaveTask(TaskStatus task)
        {
            Directory.CreateDirectory(TasksDir);

            var serializer = new XmlSerializer(typeof(TaskStatus));
            using var stream = File.Create(Path.Combine(TasksDir, $"{task.TaskId}.xml"));
            serializer.Serialize(stream, task);
        }

        private void LoadTasks()
        {
            var tasksDir = TasksDir;
            if (!Directory.Exists(tasksDir))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(tasksDir, "*.xml"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                try
                {
                    var root = XDocument.Load(file).Root;
                    string Get(string name, string fallback) => root?.Element(name)?.Value ?? fallback;

                    _tasks.TryAdd(id, new TaskStatus
                    {
                        UserName = Get(nameof(TaskStatus.UserName), string.Empty),
                        TaskId = id,
                        SignalRGroupName = Get(nameof(TaskStatus.SignalRGroupName), "Unknown"),
                        Workflow = Get(nameof(TaskStatus.Workflow), string.Empty),
                        Model = Get(nameof(TaskStatus.Model), "Unknown"),
                        Status = Get(nameof(TaskStatus.Status), PendingStatus),
                        Error = Get(nameof(TaskStatus.Error), string.Empty),
                        Progress = int.TryParse(Get(nameof(TaskStatus.Progress), "0"), out var progress) ? progress : 0,
                        ViewUrl = Get(nameof(TaskStatus.ViewUrl), string.Empty),
                        DownloadUrl = Get(nameof(TaskStatus.DownloadUrl), string.Empty),
                        LastUpdated = DateTime.TryParse(Get(nameof(TaskStatus.LastUpdated), string.Empty),
                            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastUpdated)
                            ? lastUpdated
                            : DateTime.UtcNow,                        
                    });
                }
                catch (Exception ex)
                {
                    // A corrupt task file must not prevent the application from starting
                    Serilog.Log.Error(ex, "Failed to load task file '{File}'", file);
                }
            }
        }

        #endregion

        #region SignalR

        public async Task<int> GetActiveConnectionsCount(string signalRGroupName)
        {
            var connections = await _connectionState.GetConnectionsInGroup(signalRGroupName);
            return connections.Count();
        }

        public Task SendStatusUpdate(string signalRGroupName, string message) =>
            SendToGroup(signalRGroupName, message);

        public Task SendStatusUpdate(string signalRGroupName, string message, object data) =>
            SendToGroup(signalRGroupName, message, data);

        private async Task SendToGroup(string signalRGroupName, params object[] args)
        {
            var connections = await _connectionState.GetConnectionsInGroup(signalRGroupName);
            if (connections.Any())
            {
                await _hubContext.Clients.Group(signalRGroupName).SendCoreAsync("ReceiveStatusUpdate", args);
            }
        }

        private Task SendTaskStatusUpdate(TaskStatus taskStatus)
        {
            var statusJson = JsonConvert.SerializeObject(new
            {
                // "busy" when the owner already runs MaxTasksPerUser tasks or MaxTasks run globally
                status = IsBusy(taskStatus.UserName) ? "busy" : "idle",
                // the list only contains the owner's tasks, so other users' tasks are not leaked
                runningTasks = RunningTasks(taskStatus.UserName).ToList(),
                taskStatusUpdate = taskStatus,
            }, Formatting.Indented);

            return SendStatusUpdate(taskStatus.SignalRGroupName, statusJson);
        }

        #endregion

        #region Queue

        private async Task ProcessQueueAsync(CancellationToken cancellationToken)
        {
            using var timer = new PeriodicTimer(PollInterval);

            try
            {
                do
                {
                    try
                    {
                        StartNextPendingTask();
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Error(ex, "Failed to start the next pending task");
                    }
                }
                while (await timer.WaitForNextTickAsync(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                // Shutting down
            }
        }

        private void StartNextPendingTask()
        {
            // One task at a time
            if (_tasks.Values.Any(IsRunning))
            {
                return;
            }

            var next = _tasks.Values
                .Where(t => string.Equals(t.Status, PendingStatus, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.LastUpdated)
                .FirstOrDefault();

            if (next is null)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using var taskLogger = _loggerFactory.CreateTaskLogger(next.UserName, next.TaskId);
                try
                {
                    await RunTask(taskLogger, next);
                }
                catch (Exception ex)
                {
                    await LogMessage(next.UserName, taskLogger, $"Error executing task {next.TaskId}: {ex.Message}", true);
                }
            });
        }

        public async Task RunTask(Logger taskLogger, TaskStatus taskStatus)
        {
            var taskId = taskStatus.TaskId;
            var dataPath = Path.Combine(Path.GetTempPath(), taskId);
            var modelsDir = UserModelsDir(taskStatus);

            try
            {
                await UpdateTask(taskId, "Running");

                Directory.CreateDirectory(modelsDir);

                var imagesDir = Path.Combine(dataPath, "images");
                Directory.CreateDirectory(imagesDir);
                ZipFile.ExtractToDirectory(Path.Combine(TasksDir, $"{taskId}.zip"), imagesDir, overwriteFiles: true);

                _Workflow? workflow = taskStatus.Workflow switch
                {
                    // Empty workflow: backward compatibility
                    null or "" or "openMVG-openMVS" => new openMVG_openMVS(
                        _configuration, taskLogger, _signalRLogger, taskStatus.UserName, taskId,
                        new Dictionary<string, string> { { "quality", "High" }, { "describerMethod", "AKAZE_FLOAT" } }, modelsDir),
                    "NeRFStudio" => new NeRFStudio(_configuration, taskLogger, _signalRLogger, taskStatus.UserName, taskId,
                    null,
                    modelsDir),
                    _ => null
                };

                if (workflow is null)
                {
                    await Fail(taskStatus.UserName, taskLogger, taskId, "Invalid workflow specified.");
                    return;
                }

                var succeeded = workflow switch
                {
                    openMVG_openMVS w => await w.Execute(taskStatus.Model, dataPath),
                    NeRFStudio w => await w.Execute(taskStatus.Model, dataPath),
                    _ => false
                };

                if (succeeded)
                {
                    await CompleteTask(taskId, "", workflow.ViewUrl, workflow.DownloadUrl);
                    return;
                }

                SaveFailedModelXml(taskStatus, modelsDir);
                await Fail(taskStatus.UserName, taskLogger, taskId, "Internal error.");
            }
            catch (Exception ex)
            {
                SaveFailedModelXml(taskStatus, modelsDir);
                await Fail(taskStatus.UserName, taskLogger, taskId, ex.Message);
            }
            finally
            {
                await CleanUp(taskStatus.UserName, taskLogger, dataPath);
            }
        }

        private static void SaveFailedModelXml(TaskStatus taskStatus, string modelsDir)
        {
            var workflowName = string.IsNullOrEmpty(taskStatus.Workflow) ? openMVG_openMVS.NAME : taskStatus.Workflow;
            _Workflow.SaveModelXml(workflowName, taskStatus.TaskId, taskStatus.Model, modelsDir);
        }

        private async Task Fail(string userName, Logger taskLogger, string taskId, string message)
        {
            await LogMessage(userName, taskLogger, message, true);
            await CompleteTask(taskId, message, "", "");
        }

        private async Task CleanUp(string userName, Logger taskLogger, string dataPath)
        {
            try
            {
                if (Directory.Exists(dataPath))
                {
                    Directory.Delete(dataPath, true);
                }
            }
            catch (Exception ex)
            {
                await LogMessage(userName, taskLogger, ex.Message, true);
            }
        }

        #endregion

        #region Logging

        public async Task LogMessage(string userName, Logger? taskLogger, string message, bool error = false)
        {
            if (error)
                taskLogger?.Error(message);
            else
                taskLogger?.Information(message);

            if (_signalRLogger != null)
            {
                await _signalRLogger.SendLogMessage(userName, $"{DateTime.Now:HH:mm:ss} [{(error ? "ERR" : "INF")}] {message}");
            }
        }

        #endregion

        private string UserModelsDir(TaskStatus task)
        {
            var userName = task.UserName;
            if (string.IsNullOrEmpty(userName) || userName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || userName is "." or "..")
            {
                throw new InvalidOperationException($"Invalid user name '{userName}'.");
            }

            return Path.Combine(RootModelsDir, userName);
        }
    }
}