using System.Globalization;
using System.Text;

namespace LaserIA.Core.GCode;

public static class GCodeParser
{
    public static List<GCodeCommand> ParseLines(
        IEnumerable<string> lines,
        string defaultLayerId = "C00",
        string defaultColorHex = "#38BDF8",
        GCodeStepKind stepKind = GCodeStepKind.Engraving)
    {
        var result = new List<GCodeCommand>();
        if (lines == null) return result;

        foreach (var raw in lines)
        {
            var cmd = ParseLine(raw, defaultLayerId, defaultColorHex, stepKind);
            if (cmd != null)
                result.Add(cmd);
        }
        return result;
    }

    public static GCodeCommand? ParseLine(
        string? rawLine,
        string defaultLayerId = "C00",
        string defaultColorHex = "#38BDF8",
        GCodeStepKind stepKind = GCodeStepKind.Engraving)
    {
        if (rawLine == null) return null;
        var trimmed = rawLine.Trim();
        if (trimmed.Length == 0) return null;

        string? comment = null;
        var codePart = trimmed;

        var semiIdx = trimmed.IndexOf(';');
        if (semiIdx >= 0)
        {
            comment = trimmed[(semiIdx + 1)..].Trim();
            codePart = trimmed[..semiIdx].Trim();
        }

        // Remove parenthetical comments (e.g. G90 (absolute))
        if (codePart.Contains('('))
        {
            var sb = new StringBuilder(codePart.Length);
            var depth = 0;
            foreach (var ch in codePart)
            {
                if (ch == '(') { depth++; continue; }
                if (ch == ')') { if (depth > 0) depth--; continue; }
                if (depth == 0) sb.Append(ch);
            }
            codePart = sb.ToString().Trim();
        }

        if (codePart.Length == 0)
        {
            return new GCodeCommand(trimmed, string.Empty, comment)
            {
                LayerId = defaultLayerId,
                ColorHex = defaultColorHex,
                StepKind = stepKind
            };
        }

        // System / GRBL $ commands or % markers are kept verbatim
        if (codePart.StartsWith('$') || codePart.StartsWith('%'))
        {
            return new GCodeCommand(trimmed, codePart, comment)
            {
                LayerId = defaultLayerId,
                ColorHex = defaultColorHex,
                StepKind = stepKind
            };
        }

        int? g = null, m = null;
        double? x = null, y = null, z = null, a = null, i = null, j = null, f = null, s = null;

        int pos = 0;
        while (pos < codePart.Length)
        {
            while (pos < codePart.Length && char.IsWhiteSpace(codePart[pos]))
                pos++;
            if (pos >= codePart.Length) break;

            var letter = char.ToUpperInvariant(codePart[pos]);
            pos++;
            if (!char.IsLetter(letter))
                continue;

            int numStart = pos;
            while (pos < codePart.Length && (char.IsDigit(codePart[pos]) || codePart[pos] is '.' or '-' or '+'))
                pos++;

            if (pos == numStart) continue;
            var numStr = codePart[numStart..pos];
            if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                continue;

            switch (letter)
            {
                case 'G': g = (int)Math.Round(val); break;
                case 'M': m = (int)Math.Round(val); break;
                case 'X': x = val; break;
                case 'Y': y = val; break;
                case 'Z': z = val; break;
                case 'A': a = val; break;
                case 'I': i = val; break;
                case 'J': j = val; break;
                case 'F': f = val; break;
                case 'S': s = val; break;
            }
        }

        return new GCodeCommand(trimmed, codePart, comment)
        {
            G = g,
            M = m,
            X = x,
            Y = y,
            Z = z,
            A = a,
            I = i,
            J = j,
            F = f,
            S = s,
            LayerId = defaultLayerId,
            ColorHex = defaultColorHex,
            StepKind = stepKind
        };
    }
}
