using System.Security.Claims;

namespace XRCulture3DReconstruction.Services
{
    public class ModelAccess
    {
        private readonly string _rootModelsDir;

        public ModelAccess(IConfiguration configuration)
        {
            var isLinux = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux);
            var fileStorage = isLinux ? "FileStorageLinux" : "FileStorage";

            _rootModelsDir = Path.GetFullPath(configuration[$"{fileStorage}:ModelsDir"] ?? "");
            if (string.IsNullOrEmpty(_rootModelsDir))
            {
                throw new InvalidOperationException("Models path is not configured.");
            }
        }

        public string RootFor(ClaimsPrincipal user) =>
            user.IsInRole("admin")
                ? _rootModelsDir
                : Path.GetFullPath(Path.Combine(_rootModelsDir, user.Identity!.Name!));

        /// <summary>Folder where new models of this user are written (created if missing).</summary>
        public string EnsureOutputDir(ClaimsPrincipal user)
        {
            var dir = RootFor(user);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public IEnumerable<string> ListModels(ClaimsPrincipal user)
        {
            var root = RootFor(user);
            if (!Directory.Exists(root))
            {
                return Enumerable.Empty<string>();
            }

            var option = user.IsInRole("admin") ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            return Directory.EnumerateFiles(root, "*", option)
                            .Select(f => Path.GetRelativePath(root, f));
        }

        public string? Resolve(ClaimsPrincipal user, string relativeName)
        {
            if (string.IsNullOrWhiteSpace(relativeName))
            {
                return null;
            }

            // Admin: legacy root first, then every user folder. User: only their own folder.
            foreach (var (_, dir) in OwnerFolders(user))
            {
                var root = Path.GetFullPath(dir);
                var full = Path.GetFullPath(Path.Combine(root, relativeName));
                var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    return full;
                }
            }

            return null;
        }

        public bool IsAdmin(ClaimsPrincipal user) => user.IsInRole("admin");

        /// <summary>
        /// Folders the user may browse: an admin gets the root (legacy, unassigned models) plus every user folder;
        /// a user gets only their own folder.
        /// </summary>
        public IEnumerable<(string Owner, string Dir)> OwnerFolders(ClaimsPrincipal user)
        {
            if (!IsAdmin(user))
            {
                yield return (user.Identity!.Name!, RootFor(user));
                yield break;
            }

            yield return (string.Empty, _rootModelsDir);

            if (Directory.Exists(_rootModelsDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(_rootModelsDir))
                {
                    yield return (Path.GetFileName(dir), dir);
                }
            }
        }
    }
}