namespace ShotVault.Models
{
    /// <summary>A folder that ShotVault watches and scans for media.</summary>
    public class MediaSourceDefinition
    {
        public long Id { get; set; }
        public SourceKind Kind { get; set; }
        public string DisplayName { get; set; } = "";
        public string FolderPath { get; set; } = "";
        public bool Recursive { get; set; } = true;
        public bool Enabled { get; set; } = true;
    }
}
