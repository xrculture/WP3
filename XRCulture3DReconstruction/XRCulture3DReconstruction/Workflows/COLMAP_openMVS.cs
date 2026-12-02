using Microsoft.Extensions.Configuration;
using XRCulture3DReconstruction.Services;
using XRCulture3DReconstruction.Storage;

namespace XRCulture3DReconstruction.Workflows
{
    public class COLMAP_openMVS : _Workflow
    {
        public COLMAP_openMVS(IConfiguration configuration, Serilog.ILogger logger, ISignalRLoggerService signalRLogger, 
            string signalRGroupName, string taskId, Dictionary<string, string>? options, string? modelsDir)
            : base(configuration, logger, signalRLogger, signalRGroupName, taskId, options, modelsDir)
        {
        }

        public async Task Execute(string dataPath)
        {
            await LogMessage($"*** {Name} Workflow started...");

            //#todo
            throw new NotImplementedException();

            //var openMVS = new openMVS(Configuration, Logger, SignalRLoggerService, signalRGroupName);
            //await openMVS.Execute(dataPath);
        }

        public override string Name => "COLMAP-openMVS";
    }
}
