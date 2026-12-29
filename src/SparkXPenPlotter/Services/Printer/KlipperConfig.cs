using System.Globalization;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Edits the text of the printer's Klipper configuration files (no network access here).
/// cli/manage_printer_config.py contains the same blocks: keep the two files aligned.
/// </summary>
public static class KlipperConfig
{
    /// <summary>What the printer says to who homes it while it is set up for the pen. Plain letters: it is also searched as it is.</summary>
    public const string PrintRefusal =
        "Stampante pronta per la penna: per stampare in 3D premi prima Ripristina stampa 3D in SparkX Pen Plotter Studio";

    /// <summary>
    /// Homes all the axes in plotter mode. PEN is the permission: nobody else writes it, neither a file made for printing nor the screen of
    /// the printer.
    /// </summary>
    public const string PlotterHomeCommand = "G28 PEN1";

    /// <summary>
    /// While it goes around, the printer lifts and lowers the nozzle to follow the shape of the bed it has measured: the one of Creality
    /// begins as soon as it is turned on. The heights of a pen are only a convention: it would follow a shape that is not there, and the
    /// height of the paper would depend on the place where it is read. Who does not know this command says so and goes on.
    /// </summary>
    public const string FlatBedCommand = "BED_MESH_CLEAR";

    // Present in every plotter Home Z written so far, and in the current one only.
    // They are commands, not comments, so they are also visible in the configuration Klipper is running.
    private const string PlotterMarker = "SET_KINEMATIC_POSITION Z=25.0";
    private const string CurrentPlotterMarker = PrintRefusal;

    /// <summary>
    /// Plotter Home Z: never moves towards the bed. G92 clears the contact offset of the previous
    /// drawings, so the app can tell that the contact has to be registered again.
    /// 3D prints, leveling and calibrations begin from Home: they would take this height for the real one and push the pen, or the
    /// nozzle, into the bed. Without the permission they are stopped here, before anything moves: Klipper writes all the commands of
    /// a macro before executing the first one. The drawings never home the axes.
    /// </summary>
    public static readonly string PlotterHomeBlock = string.Join('\n',
        "  {% if home_all or 'Z' in params %}",
        "    # SAFE PLOTTER HOME Z: Prevents pen crash into bed and System Error",
        "    {% if 'PEN' not in params %}",
        "      {action_raise_error(\"" + PrintRefusal + "\")}",
        "    {% endif %}",
        "    " + FlatBedCommand,
        "    " + PlotterMarker + " SET_HOMED=Z",
        "    G92 Z25.0",
        "    G91",
        "    G1 Z5.0 F600",
        "    G90",
        "    SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=z_ready VALUE=1",
        "  {% endif %}");

    /// <summary>For a printer whose macros do not remember which axes are homed: Klipper would refuse the whole Home Z.</summary>
    public static readonly string PlainPlotterHomeBlock = string.Join('\n',
        PlotterHomeBlock.Split('\n').Where(line => !line.Contains("SET_GCODE_VARIABLE")));

    public static readonly string FactoryHomeBlock = string.Join('\n',
        "  {% if home_all or 'Z' in params %}",
        "    PRES_CHECK",
        "    G4 P1000",
        "    _HOME_Z",
        "    BED_MESH_PROFILE LOAD=\"default\"",
        "  {% endif %}");

    private static readonly Regex HomeBlockStart = new(@"[ \t]*\{%-?\s*if home_all or 'Z' in params\s*-?%\}");
    private static readonly Regex IfTag = new(@"\{%-?\s*(if|endif)\b.*?%\}", RegexOptions.Singleline);

    private const string SensorSection = @"^(\[filament_switch_sensor filament_sensor\][^\n]*\n(?:(?!\[)[^\n]*\n)*?[ \t]*";
    private static readonly Regex PauseOnRunout = new(
        SensorSection + @"pause_on_runout[ \t]*[:=][ \t]*)(true|false)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex UprightFilamentPin = new(
        SensorSection + @"switch_pin[ \t]*[:=][ \t]*)nozzle_mcu:PA1(?!\d)", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    // The comment left beside the option tells that it has been turned off from here
    private const string LevelingOff = "false # true without the pen";
    private static readonly Regex ForcedLeveling = new(
        @"^(\[virtual_sdcard\][^\n]*\n(?:(?!\[)[^\n]*\n)*?[ \t]*forced_leveling[ \t]*[:=][ \t]*)(?:true|yes|on|1)(?![\w.])",
        RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>The macro whose variables tell what the printer believes about its axes.</summary>
    public const string AxisFlagsMacro = "xyz_ready";
    public const string AxisFlagsSection = "gcode_macro " + AxisFlagsMacro;

    /// <summary>Recognises the mode from sensorless.cfg or from the configuration Klipper is running.</summary>
    /// <param name="features">With the bed felt before every file the pen is not protected yet, even if Home Z is the right one.</param>
    public static PrinterHardwareMode DetectMode(string configText, PrinterFeatures? features = null)
    {
        if (configText.Contains(PlotterMarker))
        {
            return configText.Contains(CurrentPlotterMarker) && features?.HasForcedLeveling != true
                ? PrinterHardwareMode.PenPlotter
                : PrinterHardwareMode.PenPlotterOutdated;
        }
        if (configText.Contains("PRES_CHECK") && configText.Contains("_HOME_Z")) return PrinterHardwareMode.ThreeDPrinting;
        return PrinterHardwareMode.Unknown;
    }

    public static bool IsPlotterBlock(string homeBlock) => homeBlock.Contains(PlotterMarker);

    /// <summary>What matters to a pen in the configuration Klipper is running.</summary>
    /// <param name="find">The text of an option of a section. Null when it is not there.</param>
    /// <param name="axisOptions">The options of <see cref="AxisFlagsSection"/>.</param>
    public static PrinterFeatures ReadFeatures(Func<string, string, string?> find, IEnumerable<string> axisOptions)
    {
        const string variable = "variable_";
        return new PrinterFeatures
        {
            CanDeclarePosition = IsOn(find("force_move", "enable_force_move")),
            HasForcedLeveling = IsOn(find("virtual_sdcard", "forced_leveling")),
            IdleTimeout = ParseNumber(find("idle_timeout", "timeout")) is double seconds && seconds > 0 ? seconds : new PrinterFeatures().IdleTimeout,
            AxisFlags = axisOptions.Where(option => option.StartsWith(variable)).Select(option => option[variable.Length..]).ToArray()
        };
    }

    /// <summary>The words Klipper takes for a yes.</summary>
    private static bool IsOn(string? text) => text?.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "on";

    /// <summary>Null when it is not a number.</summary>
    public static double? ParseNumber(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

    /// <summary>Returns the text of the Home Z block, or null when the file does not contain it.</summary>
    public static string? FindHomeBlock(string? sensorlessCfg)
    {
        if (sensorlessCfg == null) return null;

        Match start = HomeBlockStart.Match(sensorlessCfg);
        if (!start.Success) return null;

        // The block ends at its own endif, not at the one of a nested if
        int depth = 1;
        for (Match tag = IfTag.Match(sensorlessCfg, start.Index + start.Length); tag.Success; tag = tag.NextMatch())
        {
            depth += tag.Groups[1].Value == "if" ? 1 : -1;
            if (depth == 0) return sensorlessCfg[start.Index..(tag.Index + tag.Length)];
        }
        return null;
    }

    public static string ReplaceHomeBlock(string sensorlessCfg, string currentBlock, string newBlock)
    {
        int index = sensorlessCfg.IndexOf(currentBlock, StringComparison.Ordinal);
        return sensorlessCfg[..index] + newBlock + sensorlessCfg[(index + currentBlock.Length)..];
    }

    /// <summary>Changes only pause_on_runout of the filament sensor; everything else is left as it is.</summary>
    public static string SetPauseOnRunout(string printerCfg, bool enabled) =>
        PauseOnRunout.Replace(printerCfg, "${1}" + (enabled ? "true" : "false"), 1);

    /// <summary>
    /// The filament sensor as it was before the plotter: it pauses the prints, unless in the copy of the original file it did not.
    /// Also undoes the inverted pin written by the first versions of the CLI.
    /// </summary>
    /// <param name="original">The copy of the file made before the first change, if there is one.</param>
    public static string RestoreFilamentSensor(string printerCfg, string? original)
    {
        bool wasPausing = original == null || PauseOnRunout.Match(original) is not { Success: true } option
            || option.Groups[2].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
        bool wasUpright = original != null && UprightFilamentPin.IsMatch(original);
        string restored = wasUpright ? printerCfg : UprightFilamentPin.Replace(printerCfg, "${1}!nozzle_mcu:PA1", 1);
        return SetPauseOnRunout(restored, wasPausing);
    }

    /// <summary>
    /// Some printers of Creality feel the whole bed with the nozzle before the first file they execute after being turned on,
    /// whatever it is. Where it is not written, or is already off, there is nothing to change.
    /// </summary>
    public static string StopForcedLeveling(string printerCfg) => ForcedLeveling.Replace(printerCfg, "${1}" + LevelingOff, 1);

    /// <summary>Only if it has been turned off from here.</summary>
    public static string RestoreForcedLeveling(string printerCfg) => printerCfg.Replace(LevelingOff, "true");
}
