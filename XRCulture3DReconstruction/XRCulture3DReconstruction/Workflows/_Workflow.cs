using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Workflows
{
    public abstract partial class _Workflow
    {
        private readonly Serilog.ILogger _logger;
        private readonly IConfiguration _configuration;
        private readonly ISignalRLoggerService _signalRLogger;
        private readonly string _signalRGroupName;
        private readonly string _taskId;
        private readonly Dictionary<string, string>? _options;
        private readonly string _modelsDir;

        /// <param name="modelsDir">
        /// Output folder for the model (per user). When null, the folder from configuration is used.
        /// </param>
        public _Workflow(
            IConfiguration configuration,
            Serilog.ILogger logger,
            ISignalRLoggerService signalRLogger,
            string signalRGroupName,
            string taskId,
            Dictionary<string, string>? options,
            string? modelsDir)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _signalRLogger = signalRLogger ?? throw new ArgumentNullException(nameof(signalRLogger));
            _signalRGroupName = signalRGroupName ?? throw new ArgumentNullException(nameof(signalRGroupName));
            _taskId = taskId;
            _options = options;
            _modelsDir = modelsDir ?? GetConfiguredRootModelsDir(configuration);
        }

        #region Configuration

        private static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

        public static string GetConfiguredRootModelsDir(IConfiguration configuration)
        {
            var section = IsLinux ? "FileStorageLinux" : "FileStorage";
            return configuration[$"{section}:ModelsDir"]
                ?? throw new InvalidOperationException($"'{section}:ModelsDir' is not configured.");
        }

        #endregion

        #region Process execution

        // Limit CPU usage to Cores / 5 threads (at least 1)
        public static int MaxThreads => Math.Max(1, Environment.ProcessorCount / 4);

        public int ExecuteProcess(string exePath, string args, string workingDirectory = "", int timeoutHours = 18, IEnumerable<string>? extraPathEntries = null)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = workingDirectory,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            // openMVG tools use OpenMP
            process.StartInfo.EnvironmentVariables["OMP_NUM_THREADS"] = MaxThreads.ToString();

            // IIS worker processes do not inherit the interactive user PATH
            if (extraPathEntries != null)
            {
                var currentPath = process.StartInfo.EnvironmentVariables["PATH"] ?? string.Empty;
                var injected = string.Join(Path.PathSeparator, extraPathEntries);
                process.StartInfo.EnvironmentVariables["PATH"] = $"{injected}{Path.PathSeparator}{currentPath}";
            }

            process.OutputDataReceived += (_, e) => { if (e.Data != null) LogMessage(e.Data).GetAwaiter().GetResult(); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) LogMessage(e.Data).GetAwaiter().GetResult(); };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(TimeSpan.FromHours(timeoutHours)))
            {
                LogMessage($"Process timed out after {timeoutHours} hours. Killing process...").GetAwaiter().GetResult();
                process.Kill(entireProcessTree: true);
                return -1;
            }

            process.WaitForExit();
            return process.ExitCode;
        }

        #endregion

        #region Video

        public async Task PreProcessData(string dataFolder)
        {
            var imagesDir = Path.Combine(dataFolder, "images");
            if (!Directory.Exists(imagesDir))
            {
                await LogMessage($"Images folder not found: {imagesDir}", true);
                return;
            }

            var mp4Files = Directory.GetFiles(imagesDir, "*.mp4", SearchOption.TopDirectoryOnly);
            switch (mp4Files.Length)
            {
                case 0:
                    await LogMessage("No mp4 file found in the input folder.");
                    return;
                case > 1:
                    await LogMessage($"Multiple mp4 files found ({mp4Files.Length}). Expected only 1 mp4 file.", true);
                    return;
            }

            var videoPath = mp4Files[0];
            await LogMessage($"Found video file: {Path.GetFileName(videoPath)}");

            if (await ConvertVideoToImages(videoPath, imagesDir, fps: 2, quality: 2))
            {
                File.Delete(videoPath);
                await LogMessage("Video conversion completed.");
            }
        }

        // fps: Optional frame rate (0 = extract all frames, 1 = 1 frame/second, etc.)
        // quality: JPEG quality (2-31, lower is better quality)
        public async Task<bool> ConvertVideoToImages(string videoPath, string outputDir, int fps = 0, int quality = 2)
        {
            if (!File.Exists(videoPath))
            {
                await LogMessage($"Video file not found: {videoPath}", true);
                return false;
            }

            var ffmpegPath = _configuration["ToolPaths:FFmpeg"];
            if (string.IsNullOrEmpty(ffmpegPath))
            {
                await LogMessage("FFmpeg path not configured in appsettings.json", true);
                return false;
            }

            var ffmpegExe = Path.Combine(ffmpegPath, IsLinux ? "ffmpeg" : "ffmpeg.exe");
            if (!File.Exists(ffmpegExe))
            {
                await LogMessage($"FFmpeg executable not found: {ffmpegExe}", true);
                return false;
            }

            Directory.CreateDirectory(outputDir);

            await LogMessage($"Converting video to images: {videoPath}");
            await LogMessage($"Output directory: {outputDir}");

            var fpsFilter = fps > 0 ? $"-vf fps={fps} " : "";
            var outputPattern = Path.Combine(outputDir, "frame_%04d.jpg");
            var args = $"-i \"{videoPath}\" {fpsFilter}-q:v {quality} \"{outputPattern}\"";

            await LogMessage($"FFmpeg command: {ffmpegExe} {args}");

            var exitCode = ExecuteProcess(ffmpegExe, args, extraPathEntries: [ffmpegPath]);
            if (exitCode != 0)
            {
                await LogMessage($"FFmpeg failed with exit code {exitCode}", true);
                return false;
            }

            var imageCount = Directory.GetFiles(outputDir, "*.jpg").Length;
            await LogMessage($"Successfully extracted {imageCount} frames");
            return true;
        }

        #endregion

        #region HTTP

        public async Task<HttpResponseMessage> RetryPostAsync(HttpClient client, string url, HttpContent content, int maxRetries = 3)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await client.PostAsync(url, content);
                }
                catch (HttpRequestException ex) when (attempt < maxRetries)
                {
                    await LogMessage($"Retry {attempt}/{maxRetries} for {url} after error: {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)));
                }
            }
        }

        #endregion

        #region Archives

        private async Task CreateZipAsync(string archivePath, string baseDir, string[] extensions)
        {
            var files = Directory.EnumerateFiles(baseDir, "*.*", SearchOption.AllDirectories)
                .Where(f => extensions.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)));

            using var zipStream = new FileStream(archivePath, FileMode.Create);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);

            foreach (var file in files)
            {
                await LogMessage($"Adding file to archive: {file}");
                archive.CreateEntryFromFile(file, Path.GetRelativePath(baseDir, file));
            }
        }

        public async Task CreateZipArchive(string inputDir, string outputDir, string zipName)
        {
            await LogMessage($"Creating '{zipName}'...");
            await CreateZipAsync(Path.Combine(outputDir, zipName), inputDir, [".obj", ".mtl", ".jpg"]);
            await LogMessage($"'{zipName}' created successfully.");
        }

        #endregion

        #region Library

        public async Task UpdateLibrary(string model, string inputDir)
        {
            Directory.CreateDirectory(_modelsDir);

            if (!string.IsNullOrEmpty(inputDir))
            {
                await LogMessage($"Updating model library for {_taskId}...");

                var binzPath = Path.Combine(_modelsDir, _taskId + ".binz");
                await CreateZipAsync(binzPath, Path.Combine(inputDir, "obj"), [".bin", ".jpg", ".png"]);

                ViewUrl = $"/Viewer?model={_taskId}.binz";
                DownloadUrl = $"/Storage?handler=Model&id={_taskId}.binz";
                LogUrl = $"/Storage?handler=Log&id={_taskId}.txt";

                await LogMessage($"Model library for {_taskId} updated successfully.");
            }

            SaveModelXml(Name, _taskId, model, _modelsDir, _options);
        }

        public static void SaveModelXml(string workflow, string taskId, string model, string modelsDir, Dictionary<string, string>? options = null)
        {
            var parameters = new XElement("parameters");
            if (options != null)
            {
                foreach (var (key, value) in options)
                {
                    parameters.Add(new XElement(XmlConvert.EncodeLocalName(key), value));
                }
            }

            var doc = new XDocument(
                new XDeclaration("1.0", "UTF-8", null),
                new XElement("model",
                    new XElement("input", model),
                    new XElement("workflow",
                        new XElement("name", new XCData(workflow)),
                        parameters),
                    new XElement("timeStamp", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))));

            Directory.CreateDirectory(modelsDir);
            File.WriteAllText(Path.Combine(modelsDir, $"{taskId}.xml"), doc.Declaration + Environment.NewLine + doc, new UTF8Encoding(false));
        }

        #endregion

        #region Logging

        [GeneratedRegex(@"\x1B\[[0-9;]*[a-zA-Z]")]
        private static partial Regex AnsiRegex();

        private static string StripAnsiCodes(string input) =>
            string.IsNullOrEmpty(input) ? input : AnsiRegex().Replace(input, string.Empty);

        public async Task LogMessage(string message, bool error = false)
        {
            var cleanMessage = StripAnsiCodes(message);

            if (error)
                _logger.Error(cleanMessage);
            else
                _logger.Information(cleanMessage);

            if (!string.IsNullOrEmpty(_signalRGroupName))
            {
                await _signalRLogger.SendLogMessage(_signalRGroupName, $"{DateTime.Now:HH:mm:ss} [{(error ? "ERR" : "INF")}] {cleanMessage}");
            }
        }

        #endregion

        #region Properties

        public abstract string Name { get; }
        public Serilog.ILogger Logger => _logger;
        public IConfiguration Configuration => _configuration;
        public ISignalRLoggerService SignalRLoggerService => _signalRLogger;
        public string SignalRGroupName => _signalRGroupName;
        public string TaskId => _taskId;
        public string ModelsDir => _modelsDir;
        public string ViewUrl { get; private set; } = string.Empty;
        public string DownloadUrl { get; private set; } = string.Empty;
        public string LogUrl { get; private set; } = string.Empty;
        public Dictionary<string, string>? Options => _options;

        #endregion
    }
}