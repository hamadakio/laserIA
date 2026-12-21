using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Vector;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public sealed record ParsedOrderLine(
    string ItemType, // chaveiro | placa | copo | outro
    string Name,
    string? SubText,
    string? QrPayload,
    int Quantity,
    double WidthMm,
    double HeightMm);

public sealed record OrderQuoteResult(
    bool UsedAi,
    List<ParsedOrderLine> Items,
    int TotalUnits,
    int SheetsRequired,
    double SheetWidthMm,
    double SheetHeightMm,
    double EstimatedMaterialCost,
    double EstimatedEnergyCost,
    double SuggestedSalePrice,
    double MarginPercent,
    TimeSpan EstimatedProductionTime,
    string CurrencySymbol,
    string FormattedQuoteText,
    JigBatchEngraveRequest? ReadyJigBatch);

public sealed class OrderToBatchParser
{
    private readonly IGeminiClient _ai;
    private readonly AppSettings _settings;

    public OrderToBatchParser(IGeminiClient ai, AppSettings settings)
    {
        _ai = ai;
        _settings = settings;
    }

    public async Task<OrderQuoteResult> ParseOrderAsync(
        string rawOrderText,
        double marginPercent = 120.0,
        bool useAi = true,
        CancellationToken ct = default)
    {
        var items = new List<ParsedOrderLine>();
        bool usedAi = false;

        bool hasAi = _settings.Gemini.Provider != AiProviderKind.Gemini || !string.IsNullOrWhiteSpace(_settings.Gemini.GetApiKey());
        if (useAi && hasAi && !string.IsNullOrWhiteSpace(rawOrderText))
        {
            try
            {
                string prompt = $@"Extraia os itens deste pedido de gravação laser (revise acentuação PT-BR):
""{rawOrderText}""
Converta cm para mm (1 cm = 10 mm). Retorne APENAS JSON:
{{""items"":[{{""itemType"":""chaveiro|placa|copo|outro"",""name"":""..."",""subText"":null,""qrPayload"":null,""quantity"":1,""widthMm"":45,""heightMm"":45}}]}}";

                var sb = new StringBuilder();
                await foreach (var ev in _ai.StreamChatAsync(
                    _settings.Gemini,
                    "Extraia pedidos de produção laser em JSON estruturado puro.",
                    new[] { GeminiChatMessage.User(prompt) },
                    Array.Empty<GeminiToolDefinition>(),
                    ct))
                {
                    if (ev.Kind == GeminiStreamEventKind.TextDelta && ev.TextDelta != null) sb.Append(ev.TextDelta);
                }

                var m = Regex.Match(sb.ToString(), @"\{[\s\S]*\}");
                if (m.Success)
                {
                    using var doc = JsonDocument.Parse(m.Value);
                    if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            items.Add(new ParsedOrderLine(
                                el.TryGetProperty("itemType", out var it) ? it.GetString() ?? "chaveiro" : "chaveiro",
                                el.TryGetProperty("name", out var nm) ? nm.GetString() ?? "Item" : "Item",
                                el.TryGetProperty("subText", out var st) ? st.GetString() : null,
                                el.TryGetProperty("qrPayload", out var qr) ? qr.GetString() : null,
                                el.TryGetProperty("quantity", out var qt) ? Math.Max(1, qt.GetInt32()) : 1,
                                el.TryGetProperty("widthMm", out var wm) ? Math.Clamp(wm.GetDouble(), 10, 1000) : 45,
                                el.TryGetProperty("heightMm", out var hm) ? Math.Clamp(hm.GetDouble(), 10, 1000) : 45));
                        }
                        usedAi = items.Count > 0;
                    }
                }
            }
            catch { }
        }

        if (items.Count == 0)
            items = ParseOfflineHeuristic(rawOrderText);

        var mp = _settings.Machine;
        double sheetW = mp.BedWidthMm;
        double sheetH = mp.BedHeightMm;
        double sheetAreaM2 = (sheetW * sheetH) / 1_000_000.0;

        double totalPartAreaM2 = 0.0;
        int totalUnits = 0;
        var jigTexts = new List<string>();
        var jigQrs = new List<string>();

        foreach (var item in items)
        {
            totalUnits += item.Quantity;
            totalPartAreaM2 += ((item.WidthMm + 6.0) * (item.HeightMm + 6.0) * item.Quantity) / 1_000_000.0;
            for (int k = 0; k < item.Quantity; k++)
            {
                jigTexts.Add(item.Name);
                jigQrs.Add(item.QrPayload ?? string.Empty);
            }
        }

        // Apply 78% typical sheet packing efficiency when calculating required sheets
        int sheetsRequired = Math.Max(1, (int)Math.Ceiling(totalPartAreaM2 / Math.Max(0.01, sheetAreaM2 * 0.78)));
        double estSeconds = totalUnits * 75.0; // ~1.25 min/unit avg for small engravings/cuts
        var estTime = TimeSpan.FromSeconds(estSeconds);

        double matCost = Math.Round(sheetsRequired * sheetAreaM2 * mp.MaterialCostPerM2, 2);
        double energyCost = Math.Round((estTime.TotalHours * (mp.MachinePowerDrawWatts / 1000.0)) * mp.ElectricityCostPerKwh, 2);
        double baseCost = matCost + energyCost + (estTime.TotalHours * mp.MachineHourlyRate);
        double margin = Math.Clamp(marginPercent, 0.0, 500.0);
        double salePrice = Math.Round(baseCost * (1.0 + margin / 100.0), 2);
        string cur = mp.CurrencySymbol;

        var readyBatch = new JigBatchEngraveRequest
        {
            SourceMode = JigBatchSourceMode.TextList,
            SlotTexts = jigTexts,
            SlotQrCodes = jigQrs,
            OptimizeSlotOrder = true
        };

        string quote = string.Format(
            CultureInfo.InvariantCulture,
            "Orçamento Estimado ({0} itens / {1} peças):\n• Chapas {2:0}×{3:0} mm necessárias: {4}\n• Tempo estimado: {5:hh\\:mm\\:ss}\n• Custo material: {6} {7:0.00} | Energia: {6} {8:0.00}\n• Preço sugerido (margem {9:0}%): {6} {10:0.00}",
            items.Count, totalUnits, sheetW, sheetH, sheetsRequired, estTime, cur, matCost, energyCost, margin, salePrice);

        return new OrderQuoteResult(usedAi, items, totalUnits, sheetsRequired, sheetW, sheetH, matCost, energyCost, salePrice, margin, estTime, cur, quote, readyBatch);
    }

    private static List<ParsedOrderLine> ParseOfflineHeuristic(string text)
    {
        var list = new List<ParsedOrderLine>();
        if (string.IsNullOrWhiteSpace(text)) return list;

        var parts = Regex.Split(text, @"[,;\n]+");
        var rxQty = new Regex(@"(\d+)\s*(?:x|un(?:id)?\.?)?\s*(chaveiros?|placas?|copos?|itens?)?", RegexOptions.IgnoreCase);
        var rxDim = new Regex(@"(\d+(?:[.,]\d+)?)\s*[xX×]\s*(\d+(?:[.,]\d+)?)\s*(cm|mm)?");
        var rxUrl = new Regex(@"(https?://\S+|@\w+)", RegexOptions.IgnoreCase);

        foreach (var raw in parts)
        {
            var seg = raw.Trim();
            if (seg.Length < 2) continue;
            var mq = rxQty.Match(seg);
            int qty = mq.Success && int.TryParse(mq.Groups[1].Value, out var q) ? Math.Clamp(q, 1, 500) : 1;
            string low = seg.ToLowerInvariant();
            string itemType = low.Contains("placa") ? "placa" : low.Contains("copo") ? "copo" : "chaveiro";

            double w = itemType == "placa" ? 150 : 45;
            double h = itemType == "placa" ? 100 : 45;
            var md = rxDim.Match(seg);
            if (md.Success)
            {
                double dw = double.Parse(md.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                double dh = double.Parse(md.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                bool isMm = string.Equals(md.Groups[3].Value, "mm", StringComparison.OrdinalIgnoreCase);
                w = isMm ? dw : dw * 10.0;
                h = isMm ? dh : dh * 10.0;
            }

            string? qr = null;
            var mu = rxUrl.Match(seg);
            if (mu.Success)
            {
                qr = mu.Value.StartsWith('@') ? $"https://instagram.com/{mu.Value.TrimStart('@')}" : mu.Value;
            }

            list.Add(new ParsedOrderLine(itemType, seg.Length > 36 ? seg[..36] : seg, null, qr, qty, w, h));
        }

        if (list.Count == 0)
            list.Add(new ParsedOrderLine("chaveiro", text.Trim(), null, null, 1, 45, 45));

        return list;
    }
}
