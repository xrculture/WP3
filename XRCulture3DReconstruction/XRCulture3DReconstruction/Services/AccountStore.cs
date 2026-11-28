using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Identity;

namespace XRCulture3DReconstruction.Services
{
    public record Account(string UserName, string PasswordHash, string Role);

    /// <summary>
    /// Accounts file (TAB separated, one account per line): username, BCrypt hash, role (admin|user).
    /// Lines starting with '#' are comments. The file is reloaded when it changes.
    /// </summary>
    public class AccountStore
    {
        public const string AdminRole = "admin";
        public const string UserRole = "user";

        // Verified when the user does not exist, so both outcomes take the same time
        private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString());

        private readonly IConfiguration _configuration;
        private readonly ILogger<AccountStore> _logger;
        private readonly object _lock = new();
        private IReadOnlyDictionary<string, Account> _accounts = new Dictionary<string, Account>();
        private DateTime _loadedStamp;

        public AccountStore(IConfiguration configuration, ILogger<AccountStore> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        private string FilePath
        {
            get
            {
                var section = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "FileStorageLinux" : "FileStorage";
                var dir = _configuration[$"{section}:CredentialsDir"];
                return string.IsNullOrEmpty(dir) ? string.Empty : Path.Combine(dir, "credentials.txt");
            }
        }

        /// <summary>Returns the account when the credentials are valid, otherwise null.</summary>
        public Account? Validate(string userName, string password)
        {
            var accounts = Load();
            var found = accounts.TryGetValue(userName.Trim(), out var account);

            var valid = BCrypt.Net.BCrypt.Verify(password, found ? account!.PasswordHash : DummyHash);
            return found && valid ? account : null;
        }

        public static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password);

        private IReadOnlyDictionary<string, Account> Load()
        {
            var path = FilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                _logger.LogError("Accounts file not found: '{Path}'", path);
                return _accounts;
            }

            lock (_lock)
            {
                var stamp = File.GetLastWriteTimeUtc(path);
                if (stamp == _loadedStamp)
                {
                    return _accounts;
                }

                try
                {
                    var map = new Dictionary<string, Account>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in File.ReadLines(path))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                        {
                            continue;
                        }

                        var parts = line.Split('\t');
                        if (parts.Length < 3)
                        {
                            _logger.LogWarning("Skipping malformed line in accounts file");
                            continue;
                        }

                        var name = parts[0].Trim();
                        var role = parts[2].Trim().ToLowerInvariant();

                        // The name is also a folder name, so it must be a safe single path segment
                        if (!IsValidUserName(name) || role is not (AdminRole or UserRole))
                        {
                            _logger.LogWarning("Skipping invalid account '{UserName}'", name);
                            continue;
                        }

                        map[name] = new Account(name, parts[1].Trim(), role);
                    }

                    _accounts = map;
                    _loadedStamp = stamp;
                }
                catch (Exception ex)
                {
                    // Keep the previous accounts when the file is being written
                    _logger.LogError(ex, "Error reading accounts file");
                }

                return _accounts;
            }
        }

        public static bool IsValidUserName(string name) =>
            !string.IsNullOrWhiteSpace(name)
            && name is not ("." or "..")
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}