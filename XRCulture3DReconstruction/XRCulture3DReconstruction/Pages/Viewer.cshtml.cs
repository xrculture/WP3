using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using System.Security;
using System.Xml;
using System.Xml.Linq;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Pages
{
    [Authorize]
    [IgnoreAntiforgeryToken]
    [BindProperties(SupportsGet = true)]
    public class ViewerModel : PageModel
    {
        private const int MaxRequestXmlLength = 1_000_000; // 1 MB
        private const string XmlContentType = "application/xml";
        private static readonly string[] AllowedUploadExtensions = [".zip", ".binz"];

        private readonly ILogger<ViewerModel> _logger;
        private readonly ModelAccess _modelAccess;

        public ViewerModel(ILogger<ViewerModel> logger, ModelAccess modelAccess)
        {
            _logger = logger;
            _modelAccess = modelAccess;
        }

        public string? Model { get; set; }
        public bool? ShowSettingsPanel { get; set; }
        public bool? ShowFaces { get; set; }
        public bool? ShowWireframes { get; set; }
        public bool? ShowLines { get; set; }
        public bool? ShowPoints { get; set; }
        public bool? ShowModelCS { get; set; }
        public bool? ShowWorldCS { get; set; }
        public bool? ShowNavigator { get; set; }
        public string? BackgroundColor { get; set; }
        public string? SelectionColor { get; set; }
        public string? Rotation { get; set; }
        public string? EyeVector { get; set; }
        public string? TargetVector { get; set; }
        public string? UpVector { get; set; }

        /// <summary>URL of the embedded viewer (not bound: the setter is private).</summary>
        public string ViewerUrl { get; private set; } = string.Empty;

        public IActionResult OnGet()
        {
            // #todo: set a default model when none is provided
            if (!string.IsNullOrEmpty(Model) && _modelAccess.Resolve(User, Model) is null)
            {
                // Same answer for "missing" and "not yours", so file names are not revealed
                _logger.LogWarning("User {User} requested unavailable model '{Model}'", User.Identity?.Name, Model);
                return NotFound();
            }

            ViewerUrl = BuildViewerUrl();
            return Page();
        }

        /*
        <?xml version="1.0" encoding="UTF-8"?>
        <ViewModelRequest>
            <Name>%NAME%</Name>
            <Parameters>%PARAMETERS%</Parameters>
        </ViewModelRequest>
        */
        public async Task<IActionResult> OnPostViewModelAsync()
        {
            if (!Request.HasFormContentType)
                return XmlBadRequest("Content-Type must be multipart/form-data.");

            var form = await Request.ReadFormAsync();

            // XML request part: either a file or a plain form field
            string xmlString;
            var requestFile = form.Files.GetFile("request");
            if (requestFile != null)
            {
                if (requestFile.Length > MaxRequestXmlLength)
                    return XmlBadRequest("XML request is too large. Maximum size is 1 MB.");

                using var reader = new StreamReader(requestFile.OpenReadStream());
                xmlString = await reader.ReadToEndAsync();
            }
            else
            {
                xmlString = form["request"].ToString();
            }

            if (string.IsNullOrWhiteSpace(xmlString))
                return XmlBadRequest("Missing XML request part.");
            if (xmlString.Length > MaxRequestXmlLength)
                return XmlBadRequest("XML request is too large. Maximum size is 1 MB.");

            var requestError = ValidateViewModelRequest(xmlString);
            if (requestError != null)
                return XmlBadRequest(requestError);

            // Zip file part
            var zipFile = form.Files.GetFile("file");
            if (zipFile == null || zipFile.Length == 0)
                return XmlBadRequest("Missing or empty zip file.");

            if (zipFile.ContentType != "application/zip")
                return XmlBadRequest("Invalid file type. Expected application/zip.");

            var extension = Path.GetExtension(zipFile.FileName).ToLowerInvariant();
            if (!AllowedUploadExtensions.Contains(extension))
                return XmlBadRequest($"Invalid file extension. Allowed: {string.Join(", ", AllowedUploadExtensions)}.");

            // Save into the caller's own folder, so the usual access rules apply to it
            var resultId = Guid.NewGuid().ToString();
            var fileName = resultId + extension;
            var targetPath = Path.Combine(_modelAccess.EnsureOutputDir(User), fileName);

            await using (var fs = System.IO.File.Create(targetPath))
            {
                await zipFile.CopyToAsync(fs);
            }

            _logger.LogInformation("User {User} uploaded {File}", User.Identity?.Name, fileName);

            // #todo: check the file extension and extract if needed

            var viewUrl = Url.Page("/Viewer", pageHandler: null, values: new { model = fileName },
                protocol: Request.Scheme, host: Request.Host.ToString());

            var response = ViewModelHTTPResponse.SuccessWithParameters.Replace("%PARAMETERS%",
                $"<ResultId>{resultId}</ResultId><URL>{SecurityElement.Escape(viewUrl)}</URL>");

            return Content(response, XmlContentType);
        }

        /// <summary>Returns an error message, or null when the request is valid.</summary>
        private static string? ValidateViewModelRequest(string xml)
        {
            if (!xml.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
                return "Invalid XML format.";

            XElement? root;
            try
            {
                // DTDs are prohibited: protects against entity expansion attacks
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var xmlReader = XmlReader.Create(new StringReader(xml), settings);
                root = XDocument.Load(xmlReader).Root;
            }
            catch (XmlException ex)
            {
                return $"Invalid XML format: {ex.Message}";
            }

            if (root is not { Name.LocalName: "ViewModelRequest" })
                return "XML root element must be <ViewModelRequest>.";

            var name = root.Element("Name");
            if (name == null)
                return "XML must contain <Name> element.";
            if (root.Element("Parameters") == null)
                return "XML must contain <Parameters> element.";
            if (string.IsNullOrEmpty(name.Value))
                return "Bad request: 'Name'.";

            return null;
        }

        private string BuildViewerUrl()
        {
            var query = new Dictionary<string, string?>
            {
                ["model"] = Model,
                ["showSettingsPanel"] = ToQuery(ShowSettingsPanel),
                ["showFaces"] = ToQuery(ShowFaces),
                ["showWireframes"] = ToQuery(ShowWireframes),
                ["showLines"] = ToQuery(ShowLines),
                ["showPoints"] = ToQuery(ShowPoints),
                ["showModelCS"] = ToQuery(ShowModelCS),
                ["showWorldCS"] = ToQuery(ShowWorldCS),
                ["showNavigator"] = ToQuery(ShowNavigator),
                ["backgroundColor"] = BackgroundColor,
                ["selectionColor"] = SelectionColor,
                ["rotation"] = Rotation,
                ["eyeVector"] = EyeVector,
                ["targetVector"] = TargetVector,
                ["upVector"] = UpVector,
            };

            return QueryHelpers.AddQueryString(
                Url.Content("~/viewer/viewer.html"),
                query.Where(kv => !string.IsNullOrEmpty(kv.Value)));

            static string? ToQuery(bool? value) => value is null ? null : value.Value ? "true" : "false";
        }

        private ContentResult XmlBadRequest(string message) =>
            Content(ViewModelHTTPResponse.BadRequest.Replace("%MESSAGE%", SecurityElement.Escape(message)), XmlContentType);
    }
}