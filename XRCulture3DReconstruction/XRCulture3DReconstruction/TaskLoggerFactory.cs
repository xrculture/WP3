using Serilog;
using Serilog.Core;

namespace XRCulture3DReconstruction
{
    public class TaskLoggerFactory
    {
        private readonly string _rootModelsDir;

        public TaskLoggerFactory(IConfiguration configuration)
        {
            var isLinuxPlatform = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux);
            var fileStorage = isLinuxPlatform ? "FileStorageLinux" : "FileStorage";

            _rootModelsDir = configuration[$"{fileStorage}:ModelsDir"]
                ?? throw new InvalidOperationException("Models path is not configured.");
            Directory.CreateDirectory(_rootModelsDir);
        }

        public Logger CreateTaskLogger(string userName, string taskId)
        {
            var logFileName = $"{taskId}.txt";
            var logFilePath = Path.Combine(_rootModelsDir, userName, logFileName);

            return new LoggerConfiguration()
                .WriteTo.File(logFilePath,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();
        }
    }
}