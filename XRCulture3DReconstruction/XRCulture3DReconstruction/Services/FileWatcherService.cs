using Microsoft.AspNetCore.SignalR;
using System.Runtime.InteropServices;
using XRCulture3DReconstruction.Hubs;

namespace XRCulture3DReconstruction.Services
{
    public class FileWatcherService : BackgroundService
    {
        private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(500);

        private readonly ILogger<FileWatcherService> _logger;
        private readonly IHubContext<LibraryHub> _hubContext;
        private readonly IConfiguration _configuration;
        private FileSystemWatcher? _watcher;

        // One debounce timer per owner, so a busy user doesn't delay notifications for others
        private readonly Dictionary<string, Timer> _timers = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();

        public FileWatcherService(
            ILogger<FileWatcherService> logger,
            IHubContext<LibraryHub> hubContext,
            IConfiguration configuration)
        {
            _logger = logger;
            _hubContext = hubContext;
            _configuration = configuration;
        }

        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var section = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "FileStorageLinux" : "FileStorage";
            var rootModelsDir = _configuration[$"{section}:ModelsDir"]!;

            // Create it so the watcher also works on a fresh installation
            Directory.CreateDirectory(rootModelsDir);

            _watcher = new FileSystemWatcher(rootModelsDir)
            {
                IncludeSubdirectories = true,           // ModelsDir/<user>/...
                InternalBufferSize = 64 * 1024,         // many files at once (default 8 KB can overflow)
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            _watcher.Created += OnFileChanged;
            _watcher.Deleted += OnFileChanged;
            _watcher.Changed += OnFileChanged;
            _watcher.Renamed += OnFileRenamed;
            _watcher.Error += OnError;

            stoppingToken.Register(Dispose);

            return Task.CompletedTask;
        }

        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            if (!IsTrackedFile(e.Name))
                return;

            _logger.LogInformation("Library file {ChangeType}: {Name}", e.ChangeType, e.Name);
            ScheduleNotification(GetOwner(e.Name));
        }

        private void OnFileRenamed(object sender, RenamedEventArgs e)
        {
            if (!IsTrackedFile(e.Name) && !IsTrackedFile(e.OldName))
                return;

            _logger.LogInformation("Library file renamed: {OldName} -> {Name}", e.OldName, e.Name);

            // A file may be moved between folders: notify both owners
            ScheduleNotification(GetOwner(e.OldName));
            ScheduleNotification(GetOwner(e.Name));
        }

        private void OnError(object sender, ErrorEventArgs e) =>
            _logger.LogError(e.GetException(), "FileSystemWatcher error");

        /// <summary>The owner is the first folder of the relative path; files in the root belong to nobody.</summary>
        private static string GetOwner(string? relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
                return string.Empty;

            var separator = relativePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
            return separator < 0 ? string.Empty : relativePath[..separator];
        }

        private void ScheduleNotification(string owner)
        {
            lock (_lock)
            {
                if (_timers.Remove(owner, out var existing))
                {
                    existing.Dispose();
                }

                _timers[owner] = new Timer(NotifyClients, owner, DebounceDelay, Timeout.InfiniteTimeSpan);
            }
        }

        private void NotifyClients(object? state)
        {
            var owner = (string)state!;

            lock (_lock)
            {
                if (_timers.Remove(owner, out var timer))
                {
                    timer.Dispose();
                }
            }

            // Admins see every folder; the owner sees only their own
            var groups = new List<string> { LibraryHub.AdminGroup };
            if (owner.Length > 0)
            {
                groups.Add(LibraryHub.UserGroup(owner));
            }

            _logger.LogInformation("Notifying library clients ({Groups})", string.Join(", ", groups));
            _ = _hubContext.Clients.Groups(groups).SendAsync("libraryChanged");
        }

        private static bool IsTrackedFile(string? name) =>
            name != null &&
            (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".binz", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

        public override void Dispose()
        {
            lock (_lock)
            {
                foreach (var timer in _timers.Values)
                {
                    timer.Dispose();
                }

                _timers.Clear();
            }

            _watcher?.Dispose();
            base.Dispose();
        }
    }
}