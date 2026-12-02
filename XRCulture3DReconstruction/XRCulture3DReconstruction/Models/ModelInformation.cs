namespace XRCulture3DReconstruction.Models
{
    public class ModelInformation
    {
        public string? Id { get; set; }

        /// <summary>Owner (folder name under ModelsDir). Empty for legacy models stored in the root.</summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>Id relative to the caller's root, e.g. "alice/{id}" for an admin, "{id}" for a user.</summary>
        public string? RelativeId { get; set; }

        public string? Input { get; set; }
        public string? WorkflowName { get; set; }
        public string? TimeStamp { get; set; }
        public string? ViewUrl { get; set; }
        public string? DownloadUrl { get; set; }
        public string? LogUrl { get; set; }
        public Dictionary<string, string> Parameters { get; set; } = new();

        public ModelView View { get; set; } = new();
    }
}
