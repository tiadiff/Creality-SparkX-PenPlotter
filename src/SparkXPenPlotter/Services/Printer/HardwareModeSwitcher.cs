using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Switches the printer between pen plotter and 3D printing: changes its configuration files, keeping a copy of the
/// original ones, and restarts Klipper. Nothing is written when the files are not the expected ones.
/// </summary>
public sealed class HardwareModeSwitcher(MoonrakerClient client, Action<string> report, CancellationToken ct)
{
    private const string SensorlessFile = "sensorless.cfg";
    private const string PrinterFile = "printer.cfg";
    private const string BackupSuffix = ".plotter_backup";

    public async Task<OperationResult> SetPenPlotterAsync()
    {
        report("Lettura della configurazione");
        RunningConfig? running = await client.GetRunningConfigAsync(ct); // Null when Klipper is stopped: writing its files can repair it
        if (running is { Features.CanDeclarePosition: false } && !await client.HasCommandAsync("SET_KINEMATIC_POSITION", ct))
        {
            return OperationResult.Failed("Questa stampante non accetta il comando che protegge la penna (manca «enable_force_move»): " +
                "non è stata modificata.");
        }
        string? sensorless = await client.ReadConfigFileAsync(SensorlessFile, ct);
        string? homeBlock = KlipperConfig.FindHomeBlock(sensorless);
        if (sensorless == null || homeBlock == null)
        {
            return OperationResult.Failed("Blocco Home Z non trovato in sensorless.cfg: la stampante non è stata modificata.");
        }
        string? printer = await client.ReadConfigFileAsync(PrinterFile, ct);

        // 1. Back up the original files. A file already in plotter mode must never become the backup
        report("Copia di sicurezza della configurazione");
        if (!KlipperConfig.IsPlotterBlock(homeBlock))
        {
            await client.WriteConfigFileAsync(SensorlessFile + BackupSuffix, sensorless, ct);
        }
        if (printer != null && await client.ReadConfigFileAsync(PrinterFile + BackupSuffix, ct) == null)
        {
            await client.WriteConfigFileAsync(PrinterFile + BackupSuffix, printer, ct);
        }

        // 2. Home Z that never touches the bed, no pause when there is no filament, and nobody feeling the bed before a file
        report("Modifica della configurazione");
        bool hasAxisFlag = running?.Features.AxisFlags.Contains("z_ready") ?? sensorless.Contains("variable_z_ready");
        bool isChanged = await UpdateAsync(SensorlessFile, sensorless, KlipperConfig.ReplaceHomeBlock(
            sensorless, homeBlock, hasAxisFlag ? KlipperConfig.PlotterHomeBlock : KlipperConfig.PlainPlotterHomeBlock));
        if (printer != null)
        {
            isChanged |= await UpdateAsync(
                PrinterFile, printer, KlipperConfig.StopForcedLeveling(KlipperConfig.SetPauseOnRunout(printer, false)));
        }
        return await ActivateAsync(isChanged, "pen plotter", PrinterHardwareMode.PenPlotter);
    }

    public async Task<OperationResult> Set3DPrintingAsync()
    {
        // 1. Older versions could save a file already in plotter mode as backup: that one is not usable
        report("Lettura della configurazione");
        string? backup = await client.ReadConfigFileAsync(SensorlessFile + BackupSuffix, ct);
        string? factoryBlock = KlipperConfig.FindHomeBlock(backup);
        if (factoryBlock != null && KlipperConfig.IsPlotterBlock(factoryBlock)) factoryBlock = null;

        // 2. Put back only the Home Z block: the rest of the file may have been changed in the meantime
        string? sensorless = await client.ReadConfigFileAsync(SensorlessFile, ct);
        string? homeBlock = KlipperConfig.FindHomeBlock(sensorless);
        string restored;
        if (sensorless != null && homeBlock != null)
        {
            restored = KlipperConfig.IsPlotterBlock(homeBlock)
                ? KlipperConfig.ReplaceHomeBlock(sensorless, homeBlock, factoryBlock ?? KlipperConfig.FactoryHomeBlock)
                : sensorless;
        }
        else if (backup != null && factoryBlock != null)
        {
            restored = backup;
        }
        else
        {
            return OperationResult.Failed("Blocco Home Z non trovato in sensorless.cfg e nessuna copia di fabbrica utilizzabile: " +
                "la stampante non è stata modificata.");
        }
        report("Ripristino della configurazione");
        bool isChanged = await UpdateAsync(SensorlessFile, sensorless, restored);

        // 3. Filament sensor and leveling as from factory
        string? printer = await client.ReadConfigFileAsync(PrinterFile, ct);
        if (printer != null)
        {
            string? original = await client.ReadConfigFileAsync(PrinterFile + BackupSuffix, ct);
            isChanged |= await UpdateAsync(
                PrinterFile, printer, KlipperConfig.RestoreForcedLeveling(KlipperConfig.RestoreFilamentSensor(printer, original)));
        }

        // A customized Home Z cannot be recognised once it is back: what matters is that the one of the pen is gone
        bool isCustomized = KlipperConfig.DetectMode(restored) == PrinterHardwareMode.Unknown;
        return await ActivateAsync(isChanged, isCustomized ? "stampa 3D con la Home Z personalizzata" : "stampa 3D",
            PrinterHardwareMode.ThreeDPrinting, PrinterHardwareMode.Unknown);
    }

    private async Task<bool> UpdateAsync(string filename, string? current, string updated)
    {
        if (updated == current) return false;
        await client.WriteConfigFileAsync(filename, updated, ct);
        return true;
    }

    /// <summary>Restarts Klipper and checks that it runs the requested mode: only then the change is done.</summary>
    private async Task<OperationResult> ActivateAsync(bool isChanged, string modeName, params PrinterHardwareMode[] modes)
    {
        if (!isChanged && (await client.GetStatusAsync(ct)).Link == PrinterLink.Ready && await client.IsRunningAsync(modes, ct))
        {
            return OperationResult.Done($"La stampante è già in modalità {modeName}.");
        }

        report("Riavvio di Klipper");
        return await client.RestartKlipperAsync(modes, ct)
            ? OperationResult.Done($"La stampante è in modalità {modeName}.")
            : OperationResult.Failed($"I file della modalità {modeName} sono stati salvati, ma la stampante non conferma di usarli. " +
                "NON eseguire Home Z: riavvia la stampante (se lo schermo mostra «restart», toccalo) e ripeti l'operazione.");
    }
}
