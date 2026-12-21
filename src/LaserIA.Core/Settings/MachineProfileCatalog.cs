namespace LaserIA.Core.Settings;

public sealed record MachineCatalogEntry(
    string Id,
    string Brand,
    string Model,
    string Description,
    MachineProfile Profile);

public static class MachineProfileCatalog
{
    public static IReadOnlyList<MachineCatalogEntry> GetPopularMachines() => new List<MachineCatalogEntry>
    {
        new("twotrees-tts10-pro", "TwoTrees", "TTS-10 Pro (10W)",
            "Diodo 450nm 10W, área 300×300 mm, spot 0,08 mm, foco manual 23 mm na torre espiral e motor duplo no eixo Y (aceleração segura 400 mm/s²).",
            new MachineProfile { MachineName = "TwoTrees TTS-10 Pro", LaserType = LaserType.Diode, OpticalPowerWatts = 10, BedWidthMm = 300, BedHeightMm = 300, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 23, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 400, Firmware = FirmwareKind.Grbl }),

        new("twotrees-tts55-pro", "TwoTrees", "TTS-55 Pro (5.5W)",
            "Diodo 450nm 5.5W, área 300×300 mm, spot 0,08 mm, foco manual 23 mm.",
            new MachineProfile { MachineName = "TwoTrees TTS-55 Pro", LaserType = LaserType.Diode, OpticalPowerWatts = 5.5, BedWidthMm = 300, BedHeightMm = 300, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = false, HasMotorizedZ = false, ManualFocusDistanceMm = 23, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 400, Firmware = FirmwareKind.Grbl }),

        new("twotrees-ts2-20w", "TwoTrees", "TS2 (20W Auto-Foco)",
            "Diodo 20W com área ampla 450×450 mm, eixo Z motorizado e Air Assist integrado.",
            new MachineProfile { MachineName = "TwoTrees TS2 20W", LaserType = LaserType.Diode, OpticalPowerWatts = 20, BedWidthMm = 450, BedHeightMm = 450, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = true, HasMotorizedZ = true, ManualFocusDistanceMm = 20, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 500, Firmware = FirmwareKind.Grbl }),

        new("sculpfun-s9", "Sculpfun", "S9 (5.5W)",
            "Feixe ultrafino 0,06 mm, área 410×420 mm, foco fixo 20 mm (cilindro espaçador).",
            new MachineProfile { MachineName = "Sculpfun S9", LaserType = LaserType.Diode, OpticalPowerWatts = 5.5, BedWidthMm = 410, BedHeightMm = 420, MaxPwm = 1000, MaxSpeedMmMin = 6000, HasAirAssist = false, HasMotorizedZ = false, ManualFocusDistanceMm = 20, LaserSpotMm = 0.06, SafeDualYMaxAccelMmSec2 = 450, Firmware = FirmwareKind.Grbl }),

        new("sculpfun-s30-pro-10w", "Sculpfun", "S30 Pro (10W)",
            "Diodo 10W, spot 0,06 mm, área 410×400 mm, foco 50 mm e bomba Air Assist automática (M8).",
            new MachineProfile { MachineName = "Sculpfun S30 Pro 10W", LaserType = LaserType.Diode, OpticalPowerWatts = 10, BedWidthMm = 410, BedHeightMm = 400, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 50, LaserSpotMm = 0.06, SafeDualYMaxAccelMmSec2 = 500, Firmware = FirmwareKind.Grbl }),

        new("sculpfun-s30-promax-20w", "Sculpfun", "S30 Pro Max (20W)",
            "Diodo 20W de alto corte, área 410×400 mm, spot 0,08 mm, foco 50 mm e Air Assist automático.",
            new MachineProfile { MachineName = "Sculpfun S30 Pro Max 20W", LaserType = LaserType.Diode, OpticalPowerWatts = 20, BedWidthMm = 410, BedHeightMm = 400, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 50, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 500, Firmware = FirmwareKind.Grbl }),

        new("atomstack-a10-pro", "Atomstack", "A10 / S10 Pro (10W)",
            "Diodo duplo 10W, área 410×400 mm, spot 0,08 mm, foco fixo com calço de 2 mm.",
            new MachineProfile { MachineName = "Atomstack A10 Pro", LaserType = LaserType.Diode, OpticalPowerWatts = 10, BedWidthMm = 410, BedHeightMm = 400, MaxPwm = 1000, MaxSpeedMmMin = 10000, HasAirAssist = false, HasMotorizedZ = false, ManualFocusDistanceMm = 2, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 450, Firmware = FirmwareKind.Grbl }),

        new("atomstack-a20-pro", "Atomstack", "A20 / X20 Pro (20W)",
            "Diodo quádruplo 20W, área 400×400 mm, spot 0,08 mm, foco fixo 2 mm e kit Air Assist.",
            new MachineProfile { MachineName = "Atomstack A20 Pro", LaserType = LaserType.Diode, OpticalPowerWatts = 20, BedWidthMm = 400, BedHeightMm = 400, MaxPwm = 1000, MaxSpeedMmMin = 12000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 2, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 500, Firmware = FirmwareKind.Grbl }),

        new("ortur-lm3-10w", "Ortur", "Laser Master 3 (10W)",
            "Alta velocidade até 20.000 mm/min, spot 0,05×0,10 mm, área 400×400 mm, foco dobrável embutido.",
            new MachineProfile { MachineName = "Ortur Laser Master 3", LaserType = LaserType.Diode, OpticalPowerWatts = 10, BedWidthMm = 400, BedHeightMm = 400, MaxPwm = 1000, MaxSpeedMmMin = 20000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 20, LaserSpotMm = 0.05, SafeDualYMaxAccelMmSec2 = 800, Firmware = FirmwareKind.Grbl }),

        new("xtool-d1-pro-20w", "xTool", "D1 Pro (20W)",
            "Estrutura linear de alta precisão, área 430×390 mm, diodo 20W, spot 0,08 mm, Air Assist.",
            new MachineProfile { MachineName = "xTool D1 Pro 20W", LaserType = LaserType.Diode, OpticalPowerWatts = 20, BedWidthMm = 430, BedHeightMm = 390, MaxPwm = 1000, MaxSpeedMmMin = 24000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 25, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 900, Firmware = FirmwareKind.Grbl }),

        new("creality-falcon2-22w", "Creality", "Falcon2 (22W)",
            "Diodo 22W, área 400×415 mm, spot 0,08 mm, velocidade até 25.000 mm/min e Air Assist integrado.",
            new MachineProfile { MachineName = "Creality Falcon2 22W", LaserType = LaserType.Diode, OpticalPowerWatts = 22, BedWidthMm = 400, BedHeightMm = 415, MaxPwm = 1000, MaxSpeedMmMin = 25000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 25, LaserSpotMm = 0.08, SafeDualYMaxAccelMmSec2 = 900, Firmware = FirmwareKind.Grbl }),

        new("k40-co2-40w", "K40 / Genérica", "CO2 Desktop (40W)",
            "Tubo CO2 10.6 µm 40W, área 300×200 mm, corta acrílico cristal e grava vidro direto. Foco 50,8 mm.",
            new MachineProfile { MachineName = "K40 CO2 40W", LaserType = LaserType.CO2, OpticalPowerWatts = 40, BedWidthMm = 300, BedHeightMm = 200, MaxPwm = 1000, MaxSpeedMmMin = 15000, HasAirAssist = true, HasMotorizedZ = false, ManualFocusDistanceMm = 50.8, LaserSpotMm = 0.15, SafeDualYMaxAccelMmSec2 = 1200, Firmware = FirmwareKind.Grbl })
    };

    public static MachineCatalogEntry? GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return GetPopularMachines().FirstOrDefault(m => string.Equals(m.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
