using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A request that the printer has refused or not answered. The message is written for the user.</summary>
/// <param name="isUncertain">The request may have arrived: the printer could have done what was asked anyway.</param>
public sealed class MoonrakerException(string message, HttpStatusCode? statusCode = null, bool isUncertain = false)
    : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public bool IsUncertain { get; } = isUncertain;
}

/// <summary>
/// Requests to Moonraker, the network interface of the printer. Only the transport is here: what can be asked,
/// and when, is decided by <see cref="PlotterSession"/>.
/// </summary>
public sealed class MoonrakerClient(PrinterAddress address)
{
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MacroLimit = TimeSpan.FromSeconds(60); // The macros of the printer can move the axes
    private static readonly TimeSpan RestartLimit = TimeSpan.FromSeconds(45);

    private const string StatusQuery = "/printer/objects/query?webhooks&print_stats&pause_resume" +
        "&virtual_sdcard=progress,file_position,file_size&toolhead=homed_axes,axis_minimum,axis_maximum,position" +
        "&gcode_move=position,gcode_position,homing_origin,speed_factor&extruder=target&heater_bed=target";

    // Moonraker and the firmware may wrap an error in a dictionary: {'error': …, 'message': '…'} or {"code": …, "msg": "…"}
    private static readonly Regex WrappedMessage = new(
        @"[""'](?:message|msg)[""']\s*:\s*([""'])(.*?)\1\s*[,}]", RegexOptions.Singleline);

    // What Klipper writes before the message of a macro that has refused to go on
    private static readonly Regex MacroError = new(@"^Error evaluating '[^']*': [\w.]*CommandError: ");

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5),
        UseProxy = false // The printer is on the local network
    })
    {
        Timeout = Timeout.InfiniteTimeSpan // Each request has its own limit
    };

    public PrinterAddress Address => address;

    #region State

    /// <summary>Never fails: a printer that does not answer is a state like the others.</summary>
    public async Task<PrinterStateInfo> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            return ReadStatus(await RequestAsync(HttpMethod.Get, StatusQuery, null, ReadLimit, ct));
        }
        catch (MoonrakerException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return new PrinterStateInfo { Link = PrinterLink.KlipperStopped }; // Moonraker works, but without Klipper
        }
        catch (Exception ex) when (ex is MoonrakerException || IsUnexpectedAnswer(ex))
        {
            return new PrinterStateInfo { Link = PrinterLink.Unreachable };
        }
    }

    private static PrinterStateInfo ReadStatus(byte[] answer)
    {
        using JsonDocument doc = JsonDocument.Parse(answer);
        JsonElement status = doc.RootElement.GetProperty("result").GetProperty("status");

        // What the printer does not have is missing, empty or null
        JsonElement? Find(string name, string field) =>
            status.TryGetProperty(name, out JsonElement item) && item.TryGetProperty(field, out JsonElement value)
            && value.ValueKind != JsonValueKind.Null ? value : null;
        string FindText(string name, string field) => Find(name, field)?.GetString() ?? "";
        double FindNumber(string name, string field) => Find(name, field)?.GetDouble() ?? 0;
        double[]? FindPoint(string name, string field) =>
            Find(name, field)?.EnumerateArray().Select(number => number.GetDouble()).ToArray();

        double[]? asked = FindPoint("gcode_move", "position");
        double[]? gcodePosition = FindPoint("gcode_move", "gcode_position");
        double[]? reached = FindPoint("toolhead", "position");
        double[]? min = FindPoint("toolhead", "axis_minimum");
        double[]? max = FindPoint("toolhead", "axis_maximum");

        // While a file is being executed the two can be read a moment one after the other
        bool hasSkippedMove = FindText("print_stats", "state") != "printing" && AreFar(asked, reached);
        double[]? position = hasSkippedMove ? reached : asked;

        return new PrinterStateInfo
        {
            Link = FindText("webhooks", "state") switch
            {
                "shutdown" or "error" => PrinterLink.KlipperStopped,
                "startup" => PrinterLink.KlipperStarting,
                _ => PrinterLink.Ready
            },
            LinkProblem = AsSentence(Unwrap(FindText("webhooks", "state_message")).Split('\n')[0]),

            State = FindText("print_stats", "state"),
            ErrorMessage = AsSentence(Unwrap(FindText("print_stats", "message"))),
            Filename = FindText("print_stats", "filename"),
            Progress = FindNumber("virtual_sdcard", "progress") * 100,
            FilePosition = (long)FindNumber("virtual_sdcard", "file_position"),
            FileSize = (long)FindNumber("virtual_sdcard", "file_size"),
            JobSeconds = FindNumber("print_stats", "total_duration"),
            IsPausedByMacro = Find("pause_resume", "is_paused")?.GetBoolean() ?? false,
            ExtruderTarget = FindNumber("extruder", "target"),
            BedTarget = FindNumber("heater_bed", "target"),
            SpeedPercent = 100 * (Find("gcode_move", "speed_factor")?.GetDouble() ?? 1),

            X = position?[0] ?? 0,
            Y = position?[1] ?? 0,
            Z = position?[2] ?? 0,
            HasSkippedMove = hasSkippedMove,
            OffsetZ = asked != null && gcodePosition != null ? asked[2] - gcodePosition[2] : null,
            CorrectionZ = FindPoint("gcode_move", "homing_origin")?[2],
            HomedAxes = FindText("toolhead", "homed_axes"),
            Limits = min != null && max != null ? new AxisLimits(min[0], max[0], min[1], max[1], min[2], max[2]) : null
        };
    }

    /// <summary>
    /// Where the commands should have brought the nozzle and where it is. Following a bed that is not flat the heights are a little
    /// different, and that is normal.
    /// </summary>
    private static bool AreFar(double[]? asked, double[]? reached)
    {
        const double flat = 0.05; // mm
        const double height = 2;
        return asked != null && reached != null && (Math.Abs(asked[0] - reached[0]) > flat
            || Math.Abs(asked[1] - reached[1]) > flat || Math.Abs(asked[2] - reached[2]) > height);
    }

    /// <summary>Reads the configuration Klipper is running, or null when it does not answer.</summary>
    public async Task<RunningConfig?> GetRunningConfigAsync(CancellationToken ct = default)
    {
        try
        {
            byte[] answer = await RequestAsync(HttpMethod.Get, "/printer/objects/query?configfile=config", null, ReadLimit, ct);
            using JsonDocument doc = JsonDocument.Parse(answer);
            JsonElement config = doc.RootElement.GetProperty("result").GetProperty("status")
                .GetProperty("configfile").GetProperty("config");
            PrinterFeatures features = KlipperConfig.ReadFeatures(
                (section, option) => FindOption(config, section, option), FindOptions(config, KlipperConfig.AxisFlagsSection));
            PrinterHardwareMode mode = KlipperConfig.DetectMode(Encoding.UTF8.GetString(answer), features);
            return new RunningConfig(mode, ReadMotion(config)) { Features = features };
        }
        catch (Exception ex) when (ex is MoonrakerException || IsUnexpectedAnswer(ex))
        {
            return null;
        }
    }

    /// <summary>True when the configuration Klipper is running is of one of these modes.</summary>
    public async Task<bool> IsRunningAsync(PrinterHardwareMode[] modes, CancellationToken ct = default) =>
        await GetRunningConfigAsync(ct) is RunningConfig config && modes.Contains(config.Mode);

    /// <summary>
    /// The name the printer has on the network, empty when it does not tell it. Null when at this address there is something else.
    /// </summary>
    public async Task<string?> FindNameAsync(CancellationToken ct = default)
    {
        bool isPrinter = await FindTextAsync("/server/info", "klippy_state", ct) != null;
        return isPrinter ? await FindTextAsync("/printer/info", "hostname", ct) ?? "" : null;
    }

    private async Task<string?> FindTextAsync(string path, string field, CancellationToken ct)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(await RequestAsync(HttpMethod.Get, path, null, ReadLimit, ct));
            return doc.RootElement.GetProperty("result").GetProperty(field).GetString();
        }
        catch (Exception ex) when (ex is MoonrakerException || IsUnexpectedAnswer(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// What the macros of the printer believe about its axes now. Empty when they do not tell: the printer may have been restarted
    /// with another configuration.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, double>> ReadAxisFlagsAsync(CancellationToken ct = default)
    {
        byte[] answer = await RequestAsync(
            HttpMethod.Get, $"/printer/objects/query?{Uri.EscapeDataString(KlipperConfig.AxisFlagsSection)}", null, ReadLimit, ct);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(answer);
            return doc.RootElement.GetProperty("result").GetProperty("status").GetProperty(KlipperConfig.AxisFlagsSection)
                .EnumerateObject().Where(flag => flag.Value.ValueKind == JsonValueKind.Number)
                .ToDictionary(flag => flag.Name, flag => flag.Value.GetDouble());
        }
        catch (Exception ex) when (IsUnexpectedAnswer(ex))
        {
            return new Dictionary<string, double>();
        }
    }

    /// <summary>Whether Klipper knows a command. When it does not answer it is taken for known: who uses it will be told.</summary>
    public async Task<bool> HasCommandAsync(string command, CancellationToken ct = default)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(await RequestAsync(HttpMethod.Get, "/printer/gcode/help", null, ReadLimit, ct));
            return doc.RootElement.GetProperty("result").TryGetProperty(command, out _);
        }
        catch (Exception ex) when (ex is MoonrakerException || IsUnexpectedAnswer(ex))
        {
            return true;
        }
    }

    public async Task<PrinterVersions> ReadVersionsAsync(CancellationToken ct = default) => new(
        await FindTextAsync("/printer/info", "software_version", ct) ?? "?",
        await FindTextAsync("/server/info", "moonraker_version", ct) ?? "?");

    /// <summary>The configuration Klipper is running, as it is written: the options of each section. Empty when it does not answer.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ReadConfigTextsAsync(CancellationToken ct = default)
    {
        var sections = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        try
        {
            byte[] answer = await RequestAsync(HttpMethod.Get, "/printer/objects/query?configfile=config", null, ReadLimit, ct);
            using JsonDocument doc = JsonDocument.Parse(answer);
            JsonElement config = doc.RootElement.GetProperty("result").GetProperty("status").GetProperty("configfile").GetProperty("config");
            foreach (JsonProperty section in config.EnumerateObject().Where(section => section.Value.ValueKind == JsonValueKind.Object))
            {
                sections[section.Name] = section.Value.EnumerateObject().ToDictionary(option => option.Name, option => option.Value.ToString());
            }
        }
        catch (Exception ex) when (ex is MoonrakerException || IsUnexpectedAnswer(ex))
        {
            sections.Clear();
        }
        return sections;
    }

    private static IEnumerable<string> FindOptions(JsonElement config, string section) =>
        config.TryGetProperty(section, out JsonElement options) && options.ValueKind == JsonValueKind.Object
            ? options.EnumerateObject().Select(option => option.Name)
            : Array.Empty<string>();

    private static string? FindOption(JsonElement config, string section, string option) =>
        config.TryGetProperty(section, out JsonElement options) && options.ValueKind == JsonValueKind.Object
        && options.TryGetProperty(option, out JsonElement value) ? value.ToString() : null;

    private static MotionLimits ReadMotion(JsonElement config)
    {
        double Read(string option, double usual) => KlipperConfig.ParseNumber(FindOption(config, "printer", option)) is double value && value > 0
            ? value
            : usual;

        var usual = new MotionLimits();
        return new MotionLimits(
            Read("max_accel", usual.Accel), Read("max_z_velocity", usual.ZSpeed), Read("max_z_accel", usual.ZAccel));
    }

    private static bool IsUnexpectedAnswer(Exception ex) =>
        ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException;

    #endregion

    #region Commands & Jobs

    /// <summary>Runs some G-code and waits until it has been executed.</summary>
    public Task SendGCodeAsync(string script, TimeSpan? limit = null, CancellationToken ct = default) =>
        PostAsync("/printer/gcode/script", limit ?? CommandLimit, ct, new StringContent(
            JsonSerializer.Serialize(new { script }), Encoding.UTF8, "application/json"));

    /// <summary>Copies a job to the printer without starting it: it can begin only when the whole file is there.</summary>
    public async Task UploadJobAsync(string filename, string gcode, CancellationToken ct = default)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(gcode);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("gcodes"), "root" },
            { new StringContent(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()), "checksum" },
            { FilePart(bytes, "application/octet-stream"), "file", filename }
        };

        byte[] answer;
        try
        {
            TimeSpan limit = CommandLimit + TimeSpan.FromSeconds(bytes.Length / 100_000.0); // Even with a weak Wi-Fi signal
            answer = await RequestAsync(HttpMethod.Post, "/server/files/upload", form, limit, ct);
        }
        catch (MoonrakerException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            throw new MoonrakerException("Il file è arrivato danneggiato sulla stampante: riprova.", ex.StatusCode);
        }

        if (ReadUploadedSize(answer) is long size && size != bytes.Length)
        {
            throw new MoonrakerException("Il file è arrivato incompleto sulla stampante: riprova.");
        }
    }

    /// <summary>The size of the file written on the printer. Older versions of Moonraker do not tell it.</summary>
    private static long? ReadUploadedSize(byte[] answer)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(answer);
            JsonElement result = doc.RootElement.TryGetProperty("result", out JsonElement inner) ? inner : doc.RootElement;
            return result.GetProperty("item").GetProperty("size").GetInt64();
        }
        catch (Exception ex) when (IsUnexpectedAnswer(ex))
        {
            return null;
        }
    }

    public Task StartJobAsync(string filename, CancellationToken ct = default) =>
        PostAsync($"/printer/print/start?filename={Uri.EscapeDataString(filename)}", MacroLimit, ct);

    // These run the macros of the printer, which are made for 3D prints
    public Task PauseJobAsync(CancellationToken ct = default) => PostAsync("/printer/print/pause", MacroLimit, ct);
    public Task ResumeJobAsync(CancellationToken ct = default) => PostAsync("/printer/print/resume", MacroLimit, ct);
    public Task CancelJobAsync(CancellationToken ct = default) => PostAsync("/printer/print/cancel", MacroLimit, ct);

    /// <summary>Stops everything at once, without waiting for the commands in progress. Klipper has to be restarted.</summary>
    public Task EmergencyStopAsync() =>
        RequestAsync(HttpMethod.Post, "/printer/emergency_stop", null, TimeSpan.FromSeconds(10), CancellationToken.None);

    /// <summary>
    /// Restarts Klipper and waits until it works again, in one of the given modes if there are any. Returns false if it does not.
    /// </summary>
    public async Task<bool> RestartKlipperAsync(PrinterHardwareMode[]? expectedModes = null, CancellationToken ct = default)
    {
        try
        {
            await SendGCodeAsync("FIRMWARE_RESTART", ct: ct);
        }
        catch (MoonrakerException)
        {
            // Klipper drops the connection while it restarts, so this answer says nothing about the outcome
        }

        for (DateTime end = DateTime.UtcNow + RestartLimit; DateTime.UtcNow < end;)
        {
            await Task.Delay(1500, ct);
            if ((await GetStatusAsync(ct)).Link != PrinterLink.Ready) continue;
            if (expectedModes == null || await IsRunningAsync(expectedModes, ct)) return true;
        }
        return false;
    }

    #endregion

    #region Configuration Files

    // They are handled as Latin-1: every byte is preserved, whatever their encoding is

    /// <summary>Returns null only when the file does not exist: any other failure is an exception.</summary>
    public async Task<string?> ReadConfigFileAsync(string filename, CancellationToken ct = default)
    {
        try
        {
            string path = $"/server/files/config/{filename}";
            return Encoding.Latin1.GetString(await RequestAsync(HttpMethod.Get, path, null, CommandLimit, ct));
        }
        catch (MoonrakerException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Writes the file and reads it back: Klipper would not start with an incomplete one.</summary>
    public async Task WriteConfigFileAsync(string filename, string content, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent("config"), "root" },
            { FilePart(Encoding.Latin1.GetBytes(content), "text/plain"), "file", filename }
        };
        await PostAsync("/server/files/upload", CommandLimit, ct, form);

        if (await ReadConfigFileAsync(filename, ct) != content)
        {
            throw new MoonrakerException(
                $"{filename} è stato salvato in modo incompleto: ripeti l'operazione prima di riavviare la stampante.");
        }
    }

    #endregion

    #region Transport

    /// <summary>
    /// When the connection drops, .NET sends again by itself a request that has no body, even if it has already been
    /// executed: a job would be started twice. An empty body prevents it.
    /// </summary>
    private Task PostAsync(string path, TimeSpan limit, CancellationToken ct, HttpContent? content = null) =>
        RequestAsync(HttpMethod.Post, path, content ?? new ByteArrayContent(Array.Empty<byte>()), limit, ct);

    /// <exception cref="MoonrakerException">The request has failed.</exception>
    /// <exception cref="OperationCanceledException">Interrupted by <paramref name="ct"/>.</exception>
    private async Task<byte[]> RequestAsync(HttpMethod method, string path, HttpContent? content, TimeSpan limit, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);

        HttpStatusCode statusCode;
        byte[] body;
        try
        {
            string url = $"http://{address.Host}:{address.Port}{path}";
            using var request = new HttpRequestMessage(method, url) { Content = content };
            using HttpResponseMessage response = await Http.SendAsync(request, timeout.Token);
            statusCode = response.StatusCode;
            body = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
        {
            ct.ThrowIfCancellationRequested();

            // Without a connection nothing was sent. In any other case the printer may have received the request
            bool wasNotSent = ex.InnerException is TimeoutException ||
                ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError };
            throw wasNotSent
                ? new MoonrakerException($"La stampante non è raggiungibile a {address}: controlla che sia accesa e collegata alla rete.")
                : new MoonrakerException(
                    "La stampante non ha risposto: potrebbe avere ricevuto il comando. Controlla cosa sta facendo prima di riprovare.",
                    isUncertain: true);
        }

        return (int)statusCode is >= 200 and < 300
            ? body
            : throw new MoonrakerException($"La stampante ha rifiutato la richiesta: {ReadError(statusCode, body)}", statusCode);
    }

    private static string ReadError(HttpStatusCode statusCode, byte[] body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            string message = Unwrap(doc.RootElement.GetProperty("error").GetProperty("message").ToString());
            if (message != "") return message;
        }
        catch (Exception ex) when (IsUnexpectedAnswer(ex))
        {
            // Not the usual Moonraker error: only the HTTP status is left to show
        }
        return $"{(int)statusCode} {statusCode}";
    }

    private static string Unwrap(string message)
    {
        while (WrappedMessage.Match(message) is { Success: true } inner) message = inner.Groups[2].Value;
        return MacroError.Replace(message, "").Trim();
    }

    /// <summary>What the printer says often lacks its full stop, and here other sentences may follow it.</summary>
    private static string AsSentence(string message)
    {
        string text = message.Trim();
        return text == "" || ".!?…".Contains(text[^1]) ? text : text + ".";
    }

    private static ByteArrayContent FilePart(byte[] bytes, string mediaType)
    {
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return part;
    }

    #endregion
}
