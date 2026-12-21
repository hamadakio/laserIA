using System.Globalization;
using System.Text;
using QRCoder;

namespace LaserIA.Cam.Vector;

public static class BatchCodeGenerator
{
    public static string BuildPixPayload(string pixKey, string merchantName, string merchantCity, decimal? amount = null, string txId = "***")
    {
        static string Field(string id, string value) => $"{id}{value.Length:00}{value}";
        static string Sanitize(string s, int maxLen)
        {
            var clean = new string(s.Trim().Where(c => c >= 32 && c <= 126).ToArray());
            return clean.Length > maxLen ? clean[..maxLen] : clean;
        }

        var gui = Field("00", "br.gov.bcb.pix");
        var key = Field("01", pixKey.Trim());
        var merchantAccount = Field("26", gui + key);

        var sb = new StringBuilder();
        sb.Append(Field("00", "01")); // Payload Format Indicator
        sb.Append(merchantAccount);
        sb.Append(Field("52", "0000")); // Merchant Category Code
        sb.Append(Field("53", "986"));  // Currency BRL
        if (amount.HasValue && amount.Value > 0)
            sb.Append(Field("54", amount.Value.ToString("0.00", CultureInfo.InvariantCulture)));
        sb.Append(Field("58", "BR"));
        sb.Append(Field("59", Sanitize(string.IsNullOrWhiteSpace(merchantName) ? "LOJA" : merchantName, 25)));
        sb.Append(Field("60", Sanitize(string.IsNullOrWhiteSpace(merchantCity) ? "BRASIL" : merchantCity, 15)));
        sb.Append(Field("62", Field("05", Sanitize(string.IsNullOrWhiteSpace(txId) ? "***" : txId, 25))));
        sb.Append("6304");

        ushort crc = ComputeCrc16Ccitt(Encoding.ASCII.GetBytes(sb.ToString()));
        sb.Append(crc.ToString("X4", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    public static string BuildWifiPayload(string ssid, string password, string auth = "WPA", bool hidden = false)
    {
        static string Esc(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace(":", "\\:");
        string authNorm = string.IsNullOrWhiteSpace(auth) ? "WPA" : auth.Trim().ToUpperInvariant();
        return $"WIFI:T:{authNorm};S:{Esc(ssid)};P:{Esc(password)};H:{(hidden ? "true" : "false")};;";
    }

    public static string FormatSerial(string prefix, int startNumber, int index, int padDigits = 4, string suffix = "")
    {
        int num = startNumber + Math.Max(0, index);
        int pad = Math.Clamp(padDigits, 1, 10);
        return $"{prefix}{num.ToString($"D{pad}", CultureInfo.InvariantCulture)}{suffix}";
    }

    public static string GenerateVectorQrGCode(
        string payload,
        double originXMm,
        double originYMm,
        double sizeMm,
        int speedMmMin = 2400,
        int powerPct = 50,
        int maxPwm = 1000,
        string laserMode = "M4",
        double fillIntervalMm = 0.14)
    {
        if (string.IsNullOrWhiteSpace(payload))
            throw new InvalidOperationException("Conteúdo vazio para geração de QR Code.");

        sizeMm = Math.Clamp(sizeMm, 8.0, 300.0);
        int speed = Math.Clamp(speedMmMin, 100, 15000);
        int sVal = (int)Math.Round((Math.Clamp(powerPct, 1, 100) / 100.0) * Math.Max(1, maxPwm));
        string mode = string.Equals(laserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase) ? "M3" : "M4";

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        int count = matrix.Count;
        double modSize = sizeMm / count;
        double linePitch = Math.Clamp(fillIntervalMm, 0.08, Math.Max(0.12, modSize * 0.5));
        int linesPerMod = Math.Max(1, (int)Math.Ceiling(modSize / linePitch));
        double actualStep = modSize / linesPerMod;

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA Vector QR Code ({count}x{count}, {sizeMm:0.#}mm) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        sb.AppendLine($"F{speed}");

        int lineIdx = 0;
        for (int row = count - 1; row >= 0; row--) // bottom-to-top in Y+ coordinates
        {
            double modY0 = originYMm + (count - 1 - row) * modSize;
            // Collect merged horizontal dark spans in this module row
            var spans = new List<(double X1, double X2)>();
            int col = 0;
            while (col < count)
            {
                if (!matrix[row][col]) { col++; continue; }
                int startCol = col;
                while (col < count && matrix[row][col]) col++;
                spans.Add((originXMm + startCol * modSize, originXMm + col * modSize));
            }

            if (spans.Count == 0) continue;

            for (int sub = 0; sub < linesPerMod; sub++)
            {
                double y = modY0 + (sub + 0.5) * actualStep;
                bool ltr = (lineIdx & 1) == 0;
                var ordered = ltr ? spans : Enumerable.Reverse(spans).ToList();
                foreach (var (x1, x2) in ordered)
                {
                    double sx = ltr ? x1 : x2;
                    double ex = ltr ? x2 : x1;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", sx, y));
                    sb.AppendLine($"{mode} S{sVal}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", ex));
                    sb.AppendLine("M5 S0");
                }
                lineIdx++;
            }
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    public static string GenerateCode128BarcodeGCode(
        string text,
        double originXMm,
        double originYMm,
        double widthMm,
        double heightMm,
        int speedMmMin = 2400,
        int powerPct = 55,
        int maxPwm = 1000,
        bool includeLabel = true,
        double fillIntervalMm = 0.14)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Texto vazio para código de barras Code 128.");

        widthMm = Math.Clamp(widthMm, 12.0, 300.0);
        heightMm = Math.Clamp(heightMm, 4.0, 120.0);
        int speed = Math.Clamp(speedMmMin, 100, 15000);
        int sVal = (int)Math.Round((Math.Clamp(powerPct, 1, 100) / 100.0) * Math.Max(1, maxPwm));

        var bits = EncodeCode128B(text.Trim());
        double barW = widthMm / bits.Count;
        double labelH = includeLabel ? Math.Clamp(heightMm * 0.25, 2.2, 4.5) : 0.0;
        double barH = includeLabel ? Math.Max(3.0, heightMm - labelH - 1.0) : heightMm;
        double barY0 = originYMm + (includeLabel ? labelH + 1.0 : 0.0);
        double pitch = Math.Clamp(fillIntervalMm, 0.08, Math.Max(0.12, barW * 0.5));

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA Code 128B ({text.Trim()}, {widthMm:0.#}x{heightMm:0.#}mm) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        sb.AppendLine($"F{speed}");

        // Group adjacent black modules into rectangles and fill vertically
        int i = 0;
        bool up = true;
        while (i < bits.Count)
        {
            if (!bits[i]) { i++; continue; }
            int start = i;
            while (i < bits.Count && bits[i]) i++;
            double x0 = originXMm + start * barW;
            double x1 = originXMm + i * barW;
            int passes = Math.Max(1, (int)Math.Ceiling((x1 - x0) / pitch));
            double stepX = (x1 - x0) / passes;
            for (int p = 0; p < passes; p++)
            {
                double x = x0 + (p + 0.5) * stepX;
                double sy = up ? barY0 : barY0 + barH;
                double ey = up ? barY0 + barH : barY0;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", x, sy));
                sb.AppendLine($"M4 S{sVal}");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###}", ey));
                sb.AppendLine("M5 S0");
                up = !up;
            }
        }

        if (includeLabel)
        {
            HersheyFontEngine.AppendTextGCode(sb, text.Trim(), originXMm + widthMm * 0.5, originYMm + labelH * 0.5, labelH, speed, sVal, "M3");
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    private static ushort ComputeCrc16Ccitt(byte[] bytes)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    private static List<bool> EncodeCode128B(string text)
    {
        // Standard Code 128 patterns (107 entries: 0..105 + STOP 106)
        string[] patterns =
        {
            "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213",
            "221312","231212","112232","122132","122231","113222","123122","123221","223211","221132",
            "221231","213212","223112","312131","311222","321122","321221","312212","322112","322211",
            "212123","212321","232121","111323","131123","131321","112313","132113","132311","211313",
            "231113","231311","112133","112331","132131","113123","113321","133121","313121","211331",
            "231131","213113","213311","213131","311123","311321","331121","312113","312311","332111",
            "314111","221411","431111","111224","111422","121124","121421","141122","141221","112214",
            "112412","122114","122411","142112","142211","241211","221114","413111","241112","134111",
            "111242","121142","121241","114212","124112","124211","411212","421112","421211","212141",
            "214121","412121","111143","111341","131141","114113","114311","411113","411311","113141",
            "114131","311141","411131","211412","211214","211232","2331112"
        };

        var codes = new List<int> { 104 }; // START B
        int checksum = 104;
        int pos = 1;
        foreach (char ch in text)
        {
            int val = ch >= 32 && ch <= 126 ? ch - 32 : 0;
            codes.Add(val);
            checksum += val * pos++;
        }
        codes.Add(checksum % 103);
        codes.Add(106); // STOP

        var bits = new List<bool>(codes.Count * 11 + 2);
        foreach (int code in codes)
        {
            string pat = patterns[code];
            bool bar = true;
            foreach (char wChar in pat)
            {
                int w = wChar - '0';
                for (int k = 0; k < w; k++) bits.Add(bar);
                bar = !bar;
            }
        }
        return bits;
    }
}
