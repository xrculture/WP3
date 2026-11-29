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
    public class IndexModel : PageModel
    {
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
            var isBusy = (await _signalRStatus.GetRunningTasks()).Count > 0;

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

        public IActionResult OnPostProcessGitHubFolder([FromBody] GitHubFolderRequest request)
        {
            var userName = User.Identity!.Name!;
            _ = Task.Run(() => processGitHubFolder(userName, request.Workflow, request.Owner, request.Repo, request.Branch, request.Folder, 
                request.Options, 
                "***SignalR-Log-Hub***", RootModelsDir));

            return new JsonResult(new
            {
                success = true,
                message = "Processing started successfully.",
                signalRGroupName = "***SignalR-Log-Hub***"
            });
        }

        public async Task processGitHubFolder(string userName, string workflow, string owner, string repo, string branch, string folder, Dictionary<string, string> options, string signalRGroupName, string rootModelsDir)
        {
            var taskId = Guid.NewGuid().ToString();
            var model = $"https://github.com/{owner}/{repo}/tree/{branch}/{folder}";

            _taskLogger = _loggerFactory.CreateTaskLogger(taskId);

            Directory.CreateDirectory(rootModelsDir);
            Directory.CreateDirectory(Path.Combine(rootModelsDir, userName));

            try
            {
                await _signalRStatus.AddTask(userName, taskId, "***SignalR-Status-Hub***", workflow, model, "Running");

                using (var gitHub = new GitHub(_taskLogger, _signalRLogger, signalRGroupName))
                {
                    await gitHub.Download(owner, repo, branch, folder);
                    if (!string.IsNullOrEmpty(gitHub.DataPath))
                    {
                        if (workflow == "openMVG-openMVS")
                        {
                            var openMVG_openMVS_Workflow = new openMVG_openMVS(
                                _configuration, _taskLogger, _signalRLogger, signalRGroupName, taskId, options, 
                                Path.Combine(rootModelsDir, userName));
                            if (await openMVG_openMVS_Workflow.Execute(model, gitHub.DataPath))
                            {
                                await _signalRStatus.CompleteTask(taskId, "", openMVG_openMVS_Workflow.ViewUrl, openMVG_openMVS_Workflow.DownloadUrl);
                                return;
                            }
                        }
                        else if (workflow == "NeRFStudio")
                        {
                            var NeRFStudioWorkflow = new NeRFStudio(
                                _configuration, _taskLogger, _signalRLogger, signalRGroupName, taskId, options,
                                Path.Combine(rootModelsDir, userName));
                            if (await NeRFStudioWorkflow.Execute(model, gitHub.DataPath))
                            {
                                await _signalRStatus.CompleteTask(taskId, "", NeRFStudioWorkflow.ViewUrl, NeRFStudioWorkflow.DownloadUrl);
                                return;
                            }
                        } 
                        else
                        {   await LogMessage("Invalid workflow specified.", true);
                            await _signalRStatus.CompleteTask(taskId, "Invalid workflow specified.", "", "");                
                            return;
                        }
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
            if (_taskLogger != null)
            {
                if (error)
                    _taskLogger.Error(message);
                else
                    _taskLogger.Information(message);
            }

            if (_signalRLogger != null && !string.IsNullOrEmpty("***SignalR-Log-Hub***"))
            {
                await _signalRLogger.SendLogMessage("***SignalR-Log-Hub***", $"{DateTime.Now:HH:mm:ss} [{(error ? "ERR" : "INF")}] {message}");
            }
        }

        private static string StorageSection =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "FileStorageLinux" : "FileStorage";

        private string RootModelsDir => _configuration[$"{StorageSection}:ModelsDir"]!;
    }
}