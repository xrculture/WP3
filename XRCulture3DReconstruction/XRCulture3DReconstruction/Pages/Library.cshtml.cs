using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;
using System.Xml;
using XRCulture3DReconstruction.Models;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Pages
{
    [Authorize]
    public class LibraryModel : PageModel
    {
        public record ModelGroup(string UserName, IReadOnlyList<ModelInformation> Models);

        private readonly ILogger<LibraryModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly IOperationSingleton _singletonOperation;
        private readonly ModelAccess _modelAccess;

        public LibraryModel(
            ILogger<LibraryModel> logger,
            IConfiguration configuration,
            IOperationSingleton singletonOperation,
            ModelAccess modelAccess)
        {
            _logger = logger;
            _configuration = configuration;
            _singletonOperation = singletonOperation;
            _modelAccess = modelAccess;
        }

        public bool IsAdmin => _modelAccess.IsAdmin(User);

        public IReadOnlyList<ModelGroup> ModelGroups { get; private set; } = [];

        public void OnGet()
        {
            ModelGroups = GetModelGroups();
        }

        public IActionResult OnPostSaveModelView([FromBody] ModelViewRequest request)
        {
            if (string.IsNullOrEmpty(request?.Model))
            {
                return BadRequest(new { success = false, message = "Model is required." });
            }

            // Resolve checks that the file is inside the caller's folder (admin: any folder)
            var xmlPath = _modelAccess.Resolve(User, Path.ChangeExtension(request.Model, ".xml"));
            if (xmlPath == null)
            {
                return NotFound(new { success = false, message = "Model not found." });
            }

            var id = Path.GetFileNameWithoutExtension(xmlPath);

            var xmlDoc = new XmlDocument();
            xmlDoc.Load(xmlPath);

            var viewNode = xmlDoc.SelectSingleNode("//view");
            if (viewNode == null)
            {
                var modelNode = xmlDoc.SelectSingleNode("//model") ?? xmlDoc.DocumentElement!;
                viewNode = xmlDoc.CreateElement("view");
                modelNode.AppendChild(viewNode);
            }

            var values = new (string Name, string? Value)[]
            {
                ("showSettingsPanel", request.ShowSettingsPanel?.ToString()),
                ("showFaces", request.ShowFaces?.ToString()),
                ("showWireframes", request.ShowWireframes?.ToString()),
                ("showLines", request.ShowLines?.ToString()),
                ("showPoints", request.ShowPoints?.ToString()),
                ("showModelCS", request.ShowModelCS?.ToString()),
                ("showWorldCS", request.ShowWorldCS?.ToString()),
                ("showNavigator", request.ShowNavigator?.ToString()),
                ("backgroundColor", request.BackgroundColor),
                ("selectionColor", request.SelectionColor),
                ("rotation", request.Rotation),
                ("eyeVector", request.EyeVector),
                ("targetVector", request.TargetVector),
                ("upVector", request.UpVector),
            };

            foreach (var (name, value) in values)
            {
                UpdateViewAttribute(xmlDoc, viewNode, name, value);
            }

            xmlDoc.Save(xmlPath);
            _logger.LogInformation("Model view saved for {Id} by {User}", id, User.Identity?.Name);

            return new JsonResult(new
            {
                success = true,
                message = "Model view saved successfully.",
                model = id
            });
        }

        private static void UpdateViewAttribute(XmlDocument xmlDoc, XmlNode viewNode, string elementName, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            var node = viewNode.SelectSingleNode(elementName);
            if (node == null)
            {
                node = xmlDoc.CreateElement(elementName);
                viewNode.AppendChild(node);
            }

            var attr = node.Attributes!["value"];
            if (attr == null)
            {
                attr = xmlDoc.CreateAttribute("value");
                node.Attributes.Append(attr);
            }

            attr.Value = value;
        }

        /// <summary>Models the user may see, grouped by owner. Newest first inside each group.</summary>
        public List<ModelGroup> GetModelGroups()
        {
            var groups = new List<ModelGroup>();

            foreach (var (owner, dir) in _modelAccess.OwnerFolders(User))
            {
                var models = ReadModels(owner, dir)
                    .OrderByDescending(m => ParseTimeStamp(m.TimeStamp))
                    .ToList();

                if (models.Count > 0)
                {
                    groups.Add(new ModelGroup(owner, models));
                }
            }

            // Alphabetical by user, legacy (unassigned) models last
            return groups
                .OrderBy(g => g.UserName.Length == 0)
                .ThenBy(g => g.UserName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private IEnumerable<ModelInformation> ReadModels(string owner, string dir)
        {
            if (!Directory.Exists(dir))
            {
                yield break;
            }

            var binzs = IdsWithExtension(dir, ".binz");
            var logs = IdsWithExtension(dir, ".txt");

            // Only the admin sees folders other than their own, so only they need the "owner/" prefix
            var prefix = IsAdmin && owner.Length > 0 ? $"{Uri.EscapeDataString(owner)}/" : string.Empty;

            foreach (var xmlPath in Directory.EnumerateFiles(dir, "*.xml", SearchOption.TopDirectoryOnly))
            {
                var id = Path.GetFileNameWithoutExtension(xmlPath);
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                _logger.LogInformation("Found model: {Id} at {Path}", id, xmlPath);

                var xmlDoc = new XmlDocument();
                try
                {
                    xmlDoc.Load(xmlPath);
                }
                catch (XmlException ex)
                {
                    _logger.LogWarning(ex, "Skipping invalid model XML {Path}", xmlPath);
                    continue;
                }

                var relativeId = prefix + id;
                var hasModel = binzs.Contains(id);

                var info = new ModelInformation
                {
                    Id = id,
                    UserName = owner,
                    RelativeId = relativeId,
                    Input = xmlDoc.SelectSingleNode("//model/input")?.InnerText,
                    WorkflowName = xmlDoc.SelectSingleNode("//workflow/name")?.InnerText ?? "Unknown",
                    TimeStamp = xmlDoc.SelectSingleNode("//model/timeStamp")?.InnerText ?? "Unknown",
                    DownloadUrl = hasModel ? $"/Storage?handler=Model&id={Uri.EscapeDataString(relativeId + ".binz")}" : null,
                    LogUrl = logs.Contains(id) ? $"/Storage?handler=Log&id={Uri.EscapeDataString(relativeId + ".txt")}" : null,
                    Parameters = ParseParameters(xmlDoc),
                    View = ParseView(xmlDoc)
                };
                info.ViewUrl = hasModel ? BuildViewUrl(info) : null;

                yield return info;
            }
        }

        private static HashSet<string> IdsWithExtension(string dir, string extension) =>
            Directory.EnumerateFiles(dir, "*" + extension, SearchOption.TopDirectoryOnly)
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        private static DateTime ParseTimeStamp(string? timeStamp) =>
            DateTime.TryParse(timeStamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : DateTime.MinValue;

        private static string BuildViewUrl(ModelInformation model)
        {
            var view = model.View;
            var query = new Dictionary<string, string?>
            {
                ["model"] = model.RelativeId + ".binz",
                ["showSettingsPanel"] = ToQuery(view.ShowSettingsPanel),
                ["showFaces"] = ToQuery(view.ShowFaces),
                ["showWireframes"] = ToQuery(view.ShowWireframes),
                ["showLines"] = ToQuery(view.ShowLines),
                ["showPoints"] = ToQuery(view.ShowPoints),
                ["showModelCS"] = ToQuery(view.ShowModelCS),
                ["showWorldCS"] = ToQuery(view.ShowWorldCS),
                ["showNavigator"] = ToQuery(view.ShowNavigator),
                ["backgroundColor"] = view.BackgroundColor,
                ["selectionColor"] = view.SelectionColor,
                ["rotation"] = view.Rotation,
                ["eyeVector"] = view.EyeVector,
                ["targetVector"] = view.TargetVector,
                ["upVector"] = view.UpVector,
            };

            // Skip unset values
            var set = query.Where(kv => !string.IsNullOrEmpty(kv.Value));
            return QueryHelpers.AddQueryString("/Viewer", set);

            static string? ToQuery(bool? value) => value is null ? null : value.Value ? "true" : "false";
        }

        private static Dictionary<string, string> ParseParameters(XmlDocument xmlDoc)
        {
            var parameters = new Dictionary<string, string>();
            var parametersNode = xmlDoc.SelectSingleNode("//workflow/parameters");

            if (parametersNode is { HasChildNodes: true })
            {
                foreach (XmlNode childNode in parametersNode.ChildNodes)
                {
                    if (childNode.NodeType == XmlNodeType.Element)
                    {
                        parameters[childNode.Name] = childNode.InnerText;
                    }
                }
            }

            return parameters;
        }

        /*
        <model>
            <input>...</input>
            <workflow>...</workflow>
            <timeStamp>2026-05-19 09:11:00</timeStamp>
            <view>
                <showSettingsPanel value="true" />
                ...
                <upVector value="0,1,0" />
            </view>
        </model>
        */
        private static ModelView ParseView(XmlDocument xmlDoc)
        {
            var view = new ModelView();

            var viewNode = xmlDoc.SelectSingleNode("//view");
            if (viewNode == null)
            {
                return view;
            }

            string? Value(string name) => viewNode.SelectSingleNode(name)?.Attributes?["value"]?.Value;
            bool? Flag(string name) => Value(name)?.Equals("true", StringComparison.OrdinalIgnoreCase);

            view.ShowSettingsPanel = Flag("showSettingsPanel");
            view.ShowFaces = Flag("showFaces");
            view.ShowWireframes = Flag("showWireframes");
            view.ShowLines = Flag("showLines");
            view.ShowPoints = Flag("showPoints");
            view.ShowModelCS = Flag("showModelCS");
            view.ShowWorldCS = Flag("showWorldCS");
            view.ShowNavigator = Flag("showNavigator");
            view.BackgroundColor = Value("backgroundColor");
            view.SelectionColor = Value("selectionColor");
            view.Rotation = Value("rotation");
            view.EyeVector = Value("eyeVector");
            view.TargetVector = Value("targetVector");
            view.UpVector = Value("upVector");

            return view;
        }
    }
}