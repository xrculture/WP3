using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Security;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Pages
{
    [Authorize]
    [IgnoreAntiforgeryToken]
    public class StorageModel : PageModel
    {
        private const string XmlContentType = "application/xml";

        private readonly ILogger<StorageModel> _logger;
        private readonly ModelAccess _modelAccess;

        public StorageModel(ILogger<StorageModel> logger, ModelAccess modelAccess)
        {
            _logger = logger;
            _modelAccess = modelAccess;
        }

        public void OnGet()
        {
        }

        /// <summary>Downloads a model (.binz). The id is relative to the caller's folder.</summary>
        public IActionResult OnGetModel(string? id) =>
            ServeFile(id, ".binz", "application/octet-stream", inline: false);

        /// <summary>Shows the processing log (.txt) of a model.</summary>
        public IActionResult OnGetLog(string? id) =>
            ServeFile(id, ".txt", "text/plain; charset=utf-8", inline: true);

        private IActionResult ServeFile(string? id, string requiredExtension, string contentType, bool inline)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    return Error(StatusCodes.Status400BadRequest, ViewModelHTTPResponse.BadRequest, "id is required.");
                }

                // Only the expected file type is served from this handler (no .xml, .zip, ...)
                if (!string.Equals(Path.GetExtension(id), requiredExtension, StringComparison.OrdinalIgnoreCase))
                {
                    return Error(StatusCodes.Status400BadRequest, ViewModelHTTPResponse.BadRequest,
                        $"Only '{requiredExtension}' files are supported.");
                }

                // Resolve keeps the path inside the caller's folder and checks that the file exists
                var path = _modelAccess.Resolve(User, id);
                if (path == null)
                {
                    // Same answer for "missing" and "not yours", so file names are not revealed
                    _logger.LogWarning("User {User} requested unavailable file '{Id}'", User.Identity?.Name, id);
                    return Error(StatusCodes.Status404NotFound, ViewModelHTTPResponse.NotFound, $"File '{id}' not found.");
                }

                Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
                Response.Headers.Pragma = "no-cache";
                Response.Headers.Expires = "0";
                if (inline)
                {
                    Response.Headers.ContentDisposition = "inline";
                }

                _logger.LogInformation("User {User} reads {Path}", User.Identity?.Name, path);

                // Streams the file instead of loading it into memory
                return PhysicalFile(path, contentType, inline ? null : Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error serving '{Id}'", id);
                return Error(StatusCodes.Status500InternalServerError, ViewModelHTTPResponse.ServerError, "Server error.");
            }
        }

        private ContentResult Error(int statusCode, string template, string message) => new()
        {
            StatusCode = statusCode,
            ContentType = XmlContentType,
            Content = template.Replace("%MESSAGE%", SecurityElement.Escape(message))
        };
    }
}