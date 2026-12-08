using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Serilog.Core;
using System.Runtime.InteropServices;
using XRCulture3DReconstruction.Models;
using XRCulture3DReconstruction.Services;
using XRCulture3DReconstruction.Storage;
using XRCulture3DReconstruction.Workflows;

namespace XRCulture3DReconstruction.Pages
{
    [Authorize]
    [RequestSizeLimit(2147483648)]
    [RequestFormLimits(MultipartBodyLengthLimit = 2147483648)]
    public class IndexModel : PageModel
    {
        private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".tif", ".tiff"
        };

        private const int MaxTasksPerUser = SignalRStatusService.MaxTasksPerUser;
        private const int MaxTasks = SignalRStatusService.MaxTasks;

        private readonly IConfiguration _configuration;
        private readonly TaskLoggerFactory _loggerFactory;
        private readonly ISignalRLoggerService _signalRLogger;
        private readonly ISignalRStatusService _signalRStatus;
        private readonly ModelAccess _modelAccess;
        private Logger? _taskLogger = null;

        public IndexModel(
            IConfiguration configuration,
            TaskLoggerFactory loggerFactory,
            ISignalRLoggerService signalRLogger,
            ISignalRStatusService signalRStatus,
            ModelAccess modelAccess)
        {
            _configuration = configuration;
            _loggerFactory = loggerFactory;
            _signalRLogger = signalRLogger;
            _signalRStatus = signalRStatus;
            _modelAccess = modelAccess;
        }

        public void OnGet()
        {
        }

        // Lists only the models the current user is allowed to see
        public IActionResult OnGetModels()
        {
            return new JsonResult(_modelAccess.ListModels(User).OrderBy(m => m));
        }

        public async Task<IActionResult> OnGetStatus()
        {
            var userName = _modelAccess.IsAdmin(User) ? null : User.Identity!.Name;

            var runningTasks = await _signalRStatus.GetRunningTasks(userName);
            var isBusy = await IsBusy();

            return new JsonResult(new
            {
                status = isBusy ? "busy" : "idle",
                runningTasks,
            });
        }

        public async Task<IActionResult> OnGetWorkflows()
        {
            await LogMessage("Fetching available workflows...");

            List<object> workflows = new()
            {
                new { id = "openMVG-openMVS", name = "openMVG-openMVS" }
            };

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                workflows.Add(new { id = "NeRFStudio", name = "NeRFStudio" });
            }

            return new JsonResult(workflows);
        }

        private async Task<bool> IsBusy()
        {
            var allRunning = await _signalRStatus.GetRunningTasks();
            var userRunningCount = allRunning.Count(t =>
                string.Equals(t.UserName, User.Identity!.Name, StringComparison.OrdinalIgnoreCase));
            return userRunningCount >= MaxTasksPerUser || allRunning.Count >= MaxTasks;
        }

        private IActionResult BusyResult() =>
            StatusCode(StatusCodes.Status429TooManyRequests,
                new { success = false, message = "Too many running tasks. Please try again later." });

        public async Task<IActionResult> OnPostProcessGitHubFolder([FromBody] GitHubFolderRequest request)
        {
            var userName = User.Identity!.Name!;
            var taskId = Guid.NewGuid().ToString();
            var model = $"https://github.com/{request.Owner}/{request.Repo}/tree/{request.Branch}/{request.Folder}";

            if (!await _signalRStatus.TryAddTask(userName, taskId, userName, request.Workflow, model, "Running"))
                return BusyResult();

            _ = Task.Run(() => ProcessGitHubFolder(userName, taskId, model, request.Workflow, request.Owner, request.Repo, request.Branch, request.Folder,
                request.Options,
                userName, RootModelsDir));

            return new JsonResult(new
            {
                success = true,
                message = "Processing started successfully.",
                signalRGroupName = userName
            });
        }

        public async Task<IActionResult> OnPostProcessLocalFiles(List<IFormFile> files, string workflow, string? quality)
        {
            var userName = User.Identity!.Name!;

            if (files == null || files.Count == 0)
                return BadRequest(new { success = false, message = "No files selected." });
            if (files.Any(f => !AllowedImageExtensions.Contains(Path.GetExtension(f.FileName))))
                return BadRequest(new { success = false, message = "Only JPEG, PNG and TIFF files are supported." });

            var taskId = Guid.NewGuid().ToString();
            var model = $"Local files ({files.Count})";

            if (!await _signalRStatus.TryAddTask(userName, taskId, userName, workflow, model, "Running"))
                return BusyResult();

            // Uploaded streams are only valid during the request, so save files first
            var dataPath = Path.Combine(Path.GetTempPath(), "XRCulture", Guid.NewGuid().ToString());
            try
            {
                var imagesPath = Path.Combine(dataPath, "images");
                Directory.CreateDirectory(imagesPath);
                foreach (var file in files)
                {
                    var target = Path.Combine(imagesPath, Path.GetFileName(file.FileName));
                    using var stream = System.IO.File.Create(target);
                    await file.CopyToAsync(stream);
                }
            }
            catch (Exception ex)
            {
                try { Directory.Delete(dataPath, true); } catch { }
                await _signalRStatus.CompleteTask(taskId, ex.Message, "", "");
                throw;
            }

            var options = new Dictionary<string, string> { ["quality"] = quality ?? "High" };
            var rootModelsDir = RootModelsDir;
            _ = Task.Run(() => ProcessLocalFiles(userName, taskId, model, workflow, dataPath, options, userName, rootModelsDir));

            return new JsonResult(new
            {
                success = true,
                message = "Processing started successfully.",
                signalRGroupName = userName
            });
        }

        public async Task ProcessLocalFiles(string userName, string taskId, string model, string workflow, string dataPath, Dictionary<string, string> options, string signalRGroupName, string rootModelsDir)
        {
            _taskLogger = _loggerFactory.CreateTaskLogger(userName, taskId);

            Directory.CreateDirectory(rootModelsDir);
            Directory.CreateDirectory(Path.Combine(rootModelsDir, userName));

            try
            {
                if (await RunWorkflow(workflow, model, dataPath, taskId, options, signalRGroupName, rootModelsDir, userName))
                    return;

                _Workflow.SaveModelXml(openMVG_openMVS.NAME, taskId, model, Path.Combine(rootModelsDir, userName));
                await LogMessage("Internal error.", true);
                await _signalRStatus.CompleteTask(taskId, "Internal error.", "", "");
            }
            catch (Exception ex)
            {
                _Workflow.SaveModelXml(openMVG_openMVS.NAME, taskId, model, Path.Combine(rootModelsDir, userName));
                await LogMessage(ex.Message, true);
                await _signalRStatus.CompleteTask(taskId, ex.Message, "", "");
            }
            finally
            {
                _taskLogger.Dispose();
                _taskLogger = null;
                try { Directory.Delete(dataPath, true); } catch { }
            }
        }

        // Returns true when the task was completed (successfully or with invalid workflow)
        private async Task<bool> RunWorkflow(string workflow, string model, string dataPath, string taskId, Dictionary<string, string> options, string signalRGroupName, string rootModelsDir, string userName)
        {
            if (workflow == "openMVG-openMVS")
            {
                var wf = new openMVG_openMVS(
                    _configuration, _taskLogger!, _signalRLogger, signalRGroupName, taskId, options,
                    Path.Combine(rootModelsDir, userName));
                if (await wf.Execute(model, dataPath))
                {
                    await _signalRStatus.CompleteTask(taskId, "", wf.ViewUrl, wf.DownloadUrl);
                    return true;
                }
                return false;
            }

            if (workflow == "NeRFStudio")
            {
                var wf = new NeRFStudio(
                    _configuration, _taskLogger!, _signalRLogger, signalRGroupName, taskId, options,
                    Path.Combine(rootModelsDir, userName));
                if (await wf.Execute(model, dataPath))
                {
                    await _signalRStatus.CompleteTask(taskId, "", wf.ViewUrl, wf.DownloadUrl);
                    return true;
                }
                return false;
            }

            await LogMessage("Invalid workflow specified.", true);
            await _signalRStatus.CompleteTask(taskId, "Invalid workflow specified.", "", "");
            return true;
        }

        public async Task ProcessGitHubFolder(string userName, string taskId, string model, string workflow, string owner, string repo, string branch, string folder, Dictionary<string, string> options, string signalRGroupName, string rootModelsDir)
        {
            _taskLogger = _loggerFactory.CreateTaskLogger(userName, taskId);

            Directory.CreateDirectory(rootModelsDir);
            Directory.CreateDirectory(Path.Combine(rootModelsDir, userName));

            try
            {
                using (var gitHub = new GitHub(_taskLogger, _signalRLogger, signalRGroupName))
                {
                    await gitHub.Download(owner, repo, branch, folder);
                    if (!string.IsNullOrEmpty(gitHub.DataPath))
                    {
                        if (await RunWorkflow(workflow, model, gitHub.DataPath, taskId, options, signalRGroupName, rootModelsDir, userName))
                            return;
                    }
                }

                _Workflow.SaveModelXml(openMVG_openMVS.NAME, taskId, model, Path.Combine(rootModelsDir, userName));
                await LogMessage("Internal error.", true);
                await _signalRStatus.CompleteTask(taskId, "Internal error.", "", "");
            }
            catch (Exception ex)
            {
                _Workflow.SaveModelXml(openMVG_openMVS.NAME, taskId, model, Path.Combine(rootModelsDir, userName));
                await LogMessage(ex.Message, true);
                await _signalRStatus.CompleteTask(taskId, ex.Message, "", "");
                return;
            }
            finally
            {
                _taskLogger.Dispose();
                _taskLogger = null;
            }
        }

        public async Task LogMessage(string message, bool error = false)
        {
            if (_taskLogger is not null)
            {
                if (error)
                    _taskLogger.Error(message);
                else
                    _taskLogger.Information(message);
            }

            try
            {
                if (_taskLogger != null)
                {
                    if (error)
                        _taskLogger.Error(message);
                    else
                        _taskLogger.Information(message);
                }
                if (_signalRLogger != null)
                {
                    await _signalRLogger.SendLogMessage(User.Identity!.Name!, $"{DateTime.Now:HH:mm:ss} [{(error ? "ERR" : "INF")}] {message}");
                }
            }
            catch (Exception ex)
            {
                if (_taskLogger is not null)
                    _taskLogger.Error($"Error logging message: {ex.Message}");
                else
                    Console.WriteLine($"Error logging message: {ex.Message}");
            }
        }

        private static string StorageSection =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "FileStorageLinux" : "FileStorage";

        private string RootModelsDir => _configuration[$"{StorageSection}:ModelsDir"]!;
    }
}