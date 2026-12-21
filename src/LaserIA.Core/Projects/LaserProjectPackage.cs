using System.Text.Json;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;

namespace LaserIA.Core.Projects;

public sealed class LaserProjectPackage
{
    public int Version { get; set; } = 1;
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public string JobName { get; set; } = "Projeto LaserIA";
    public string? ActiveImageName { get; set; }
    public string? ActiveImageBase64 { get; set; }
    public string? ActiveVectorName { get; set; }
    public string? ActiveVectorText { get; set; }
    public bool IsDxf { get; set; }
    public double UserRotationDeg { get; set; }
    public JsonElement? RasterConfigJson { get; set; }
    public List<LaserLayer> Layers { get; set; } = new();
    public CutAroundConfig? CutAroundConfig { get; set; }
    public JsonElement? ActiveJigJson { get; set; }
    public string? RawGCodeText { get; set; }
}
