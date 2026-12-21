using System.Globalization;
using System.Text;

namespace LaserIA.Core.GCode;

public enum GCodeStepKind
{
    Engraving = 0,
    CutAround = 1,
    Framing = 2
}

public enum SegmentKind
{
    Travel = 0,
    Engrave = 1,
    Cut = 2,
    Framing = 3
}

public sealed record RenderSegment(
    double X1,
    double Y1,
    double Z1,
    double X2,
    double Y2,
    double Z2,
    double Power01,
    SegmentKind Kind,
    string LayerId,
    string ColorHex);

public readonly record struct BoundingBox(
    double MinX,
    double MaxX,
    double MinY,
    double MaxY,
    double MinZ,
    double MaxZ,
    bool IsValid)
{
    public double Width => IsValid ? MaxX - MinX : 0.0;
    public double Height => IsValid ? MaxY - MinY : 0.0;
    public double CenterX => IsValid ? (MinX + MaxX) * 0.5 : 0.0;
    public double CenterY => IsValid ? (MinY + MaxY) * 0.5 : 0.0;

    public static BoundingBox Empty => new(0, 0, 0, 0, 0, 0, false);
}

public sealed class GCodeCommand
{
    public string RawLine { get; }
    public string CleanLine { get; }
    public string? Comment { get; }

    public int? G { get; init; }
    public int? M { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? Z { get; init; }
    public double? A { get; init; }
    public double? I { get; init; }
    public double? J { get; init; }
    public double? F { get; init; }
    public double? S { get; init; }

    public string LayerId { get; set; } = "C00";
    public string ColorHex { get; set; } = "#38BDF8";
    public GCodeStepKind StepKind { get; set; } = GCodeStepKind.Engraving;

    public bool IsMovement => G is 0 or 1 or 2 or 3 || X.HasValue || Y.HasValue || Z.HasValue || A.HasValue;
    public bool IsArc => G is 2 or 3;
    public bool IsEmpty => string.IsNullOrWhiteSpace(CleanLine);

    public GCodeCommand(string rawLine, string cleanLine, string? comment = null)
    {
        RawLine = rawLine;
        CleanLine = cleanLine;
        Comment = comment;
    }

    public GCodeCommand Clone() => new(RawLine, CleanLine, Comment)
    {
        G = G,
        M = M,
        X = X,
        Y = Y,
        Z = Z,
        A = A,
        I = I,
        J = J,
        F = F,
        S = S,
        LayerId = LayerId,
        ColorHex = ColorHex,
        StepKind = StepKind
    };

    public string FormatCommand(
        double? xOverride = null,
        double? yOverride = null,
        double? zOverride = null,
        double? iOverride = null,
        double? jOverride = null)
    {
        if (IsEmpty)
            return RawLine.Trim();

        var sb = new StringBuilder();
        if (G.HasValue) sb.Append('G').Append(G.Value).Append(' ');
        if (M.HasValue) sb.Append('M').Append(M.Value).Append(' ');

        var x = xOverride ?? X;
        var y = yOverride ?? Y;
        var z = zOverride ?? Z;
        var i = iOverride ?? I;
        var j = jOverride ?? J;

        if (x.HasValue) sb.Append('X').Append(x.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (y.HasValue) sb.Append('Y').Append(y.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (z.HasValue) sb.Append('Z').Append(z.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (A.HasValue) sb.Append('A').Append(A.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (i.HasValue) sb.Append('I').Append(i.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (j.HasValue) sb.Append('J').Append(j.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        if (F.HasValue) sb.Append('F').Append(F.Value.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
        if (S.HasValue) sb.Append('S').Append(S.Value.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');

        if (sb.Length == 0)
            return CleanLine;

        return sb.ToString().TrimEnd();
    }

    public override string ToString() => CleanLine;
}
