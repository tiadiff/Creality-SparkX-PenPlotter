using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

// The printer: its address, how it is configured and the emergency stop
public partial class MainWindow
{
    private string? _addressProblem; // What is written in the box is not an address: until it is corrected nothing is drawn
    private CancellationTokenSource? _search; // Of the printers on the network, as long as it is in progress
    private PrinterReport? _report; // Of the last check
    private string _reportText = "";
    private bool _isReportSaved;

    /// <summary>
    /// Why nothing can be asked to the printer now. A small move of the pen is not a reason: what is asked is done right
    /// after it.
    /// </summary>
    private string? BusyProblem => _isPreparingJob || (_session.Activity != null && !_session.IsStepping)
        ? "Attendi la fine dell'operazione in corso."
        : null;

    /// <summary>Why the printer cannot be changed now. If it no longer answers it may have a new address.</summary>
    private string? ChangeProblem => BusyProblem ?? (ActiveRun != null && _session.Status.Link == PrinterLink.Ready
        ? "Attendi la fine del lavoro prima di cambiare stampante."
        : null);

    private void UpdatePrinterCard()
    {
        PrinterStateInfo status = _session.Status;
        PrinterHardwareMode? mode = _session.Mode;
        bool isStopped = status.Link == PrinterLink.KlipperStopped;

        CardPrinter.Summary = _session.Address?.ToString() ?? "Indirizzo da scrivere";
        CardPrinter.IsDone = _addressProblem == null && (_session.PenProblem == null || ActiveRun != null);
        TxtPrinterInfo.Text = DescribePrinter(status);

        // Writing the configuration again can also be the way to repair a printer that does not start
        Show(BtnRestartKlipper, isStopped);
        Show(BtnPreparePlotter, isStopped || mode is not (null or PrinterHardwareMode.PenPlotter));
        Show(BtnAcceptMode, mode == PrinterHardwareMode.Unknown && !_session.IsUnknownModeAccepted);
        Show(BtnRestorePrinting, isStopped || mode is not (null or PrinterHardwareMode.ThreeDPrinting));

        string? problem = BusyProblem ?? (isStopped ? null : status.BlockingReason);
        foreach (Button button in new[] { BtnRestartKlipper, BtnPreparePlotter, BtnAcceptMode, BtnRestorePrinting })
        {
            Enable(button, problem);
        }

        Show(BtnCheckPrinter, status.Link is not (PrinterLink.Connecting or PrinterLink.Unreachable));
        Enable(BtnCheckPrinter, BusyProblem);

        Enable(TxtAddress, ChangeProblem);
        Enable(BtnConnect, ChangeProblem);
        Enable(BtnFindPrinter, ChangeProblem ?? (_search != null ? "Ricerca in corso…" : null));
        Enable(FoundPanel, ChangeProblem);
        Show(FoundPanel, FoundPanel.HasItems);
    }

    private string DescribePrinter(PrinterStateInfo status)
    {
        if (_addressProblem != null) return _addressProblem;
        if (_session.Address == null) return "Scrivi l'indirizzo della stampante: lo trovi sul suo schermo, nelle impostazioni di rete.";
        if (status.Link == PrinterLink.Connecting) return "Collegamento in corso…";
        if (status.Link == PrinterLink.Ready && ActiveRun != null) return "Sta eseguendo il lavoro avviato da qui.";

        return _session.PenProblem ?? (_session.Mode == PrinterHardwareMode.PenPlotter
            ? "Modalità plotter: la Home Z è protetta e il sensore del filamento non ferma i disegni."
            : "Configurazione personalizzata: azzera gli assi dallo schermo della stampante.");
    }

    /// <summary>Asks something to the printer and shows the outcome.</summary>
    private async Task<bool> RunAsync(Func<Task<OperationResult>> operation)
    {
        HideMessage();
        bool wasMovingPen = JogPanel.IsKeyboardFocusWithin;
        OperationResult result = await operation();

        // While it could not be used the panel has lost the keyboard: the arrows go on moving the pen
        if (wasMovingPen && Keyboard.FocusedElement is null or Window) JogPanel.Focus();

        if (result.Message != "")
        {
            MessageKind kind = result.Success ? MessageKind.Success : result.IsUncertain ? MessageKind.Warning : MessageKind.Error;
            ShowMessage(kind, result.Message);
        }
        return result.Success;
    }

    #region Connection

    /// <summary>Uses the address in the box. An incomplete one is not tried: it could belong to another device.</summary>
    /// <returns>False when nothing has been asked to the printer.</returns>
    private async Task<bool> ConnectAsync()
    {
        await _session.WaitForStepAsync();
        if (_question != null) return false; // It has taken the keyboard from the box, which is read again after the answer
        if (ChangeProblem != null)
        {
            ShowAddress(_session.Address);
            return false;
        }

        if (PrinterAddress.Parse(TxtAddress.Text) is not PrinterAddress address)
        {
            _addressProblem = "Indirizzo incompleto: scrivi per esempio 192.168.1.50.";
            TxtAddress.SetResourceReference(BackgroundProperty, "InvalidBrush");
            UpdateUi();
            return false;
        }

        ShowAddress(address);
        if (address != _session.Address)
        {
            bool isSamePrinter = await IsSamePrinterAsync(address);
            if (ChangeProblem != null) // While the question was open the printer of before has answered
            {
                ShowAddress(_session.Address);
                return false;
            }

            _search?.Cancel();
            FoundPanel.ItemsSource = null;

            // What was known belongs to the printer of before
            _hadContact = false;
            _sheet.Clear();
            _mountedPen = null;
            _report = null;
            _session.Connect(address, isSamePrinter);
            SavePreferences();
            UpdateUi();
            await RestoreSheetAsync(address); // Before any answer of the printer, which tells how it has gone on
        }
        UpdateUi();
        _pollTimer.Start();
        await _session.PollAsync();
        return true;
    }

    private void ShowAddress(PrinterAddress? address)
    {
        _addressProblem = null;
        TxtAddress.ClearValue(BackgroundProperty);
        TxtAddress.Text = address?.ToString() ?? "";
        UpdateUi();
    }

    /// <summary>The router may have given a new address to the printer, which is still the one with the sheet left half way.</summary>
    private async Task<bool> IsSamePrinterAsync(PrinterAddress address)
    {
        bool isLost = _session.Status.Link is PrinterLink.Unreachable or PrinterLink.Connecting;
        if (_session.Address is not PrinterAddress before || !isLost) return false;
        if (await _savedSheet is not { IsInUse: true } saved || saved.PrinterAddress != before.ToString()) return false;

        bool isSame = await ConfirmAsync("È la stessa stampante?",
            $"Prima era all'indirizzo {before} e non risponde più. Se è la stessa, con un indirizzo nuovo, il programma ritrova " +
            "il disegno lasciato sul foglio.",
            "Sì, è la stessa", declineText: "No, è un'altra");
        if (isSame)
        {
            SavedSheet moved = saved with { PrinterAddress = address.ToString() };
            _savedSheet = Task.FromResult<SavedSheet?>(moved);
            SheetStore.Save(moved);
        }
        return isSame;
    }

    /// <summary>The user is waiting for an answer, even when it is the same as before.</summary>
    private async Task RetryConnectionAsync()
    {
        HideMessage();
        if (await ConnectAsync() && _session.Status.Link == PrinterLink.Unreachable)
        {
            ShowMessage(MessageKind.Error, _session.Status.BlockingReason!);
        }
    }

    private async void BtnConnect_Click(object sender, RoutedEventArgs e) => await RetryConnectionAsync();

    private async void TxtAddress_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        await RetryConnectionAsync();
    }

    private async void TxtAddress_LostFocus(object sender, RoutedEventArgs e) => await ConnectAsync();

    #endregion

    #region Search

    /// <summary>Looks for the printers on the network. If there is only one, and none is connected, it is used at once.</summary>
    private async Task FindPrinterAsync()
    {
        if (_search != null) return;

        HideMessage();
        FoundPanel.ItemsSource = null;
        string written = TxtAddress.Text;
        List<FoundPrinter> printers;
        using var search = new CancellationTokenSource();
        _search = search;
        UpdateUi();
        try
        {
            printers = await PrinterFinder.FindAsync(search.Token);
        }
        catch (OperationCanceledException)
        {
            return; // In the meantime an address has been written
        }
        finally
        {
            _search = null;
            UpdateUi();
        }

        bool isConnected = _session.Status.Link is not (PrinterLink.Unreachable or PrinterLink.Connecting);
        bool isInUse = _question != null || ChangeProblem != null || TxtAddress.Text != written; // An address is being written
        switch (printers)
        {
            case []:
                ShowMessage(MessageKind.Warning, "Nessuna stampante trovata nella rete di questo computer. Controlla che sia accesa e collegata " +
                    "alla stessa rete; altrimenti scrivi l'indirizzo che vedi sul suo schermo, nelle impostazioni di rete.");
                if (_question == null) AskAddress();
                break;
            case [FoundPrinter printer] when isConnected && printer.Address == _session.Address:
                ShowMessage(MessageKind.Info, "Nella rete c'è solo la stampante già collegata.");
                break;
            case [FoundPrinter printer] when !isConnected && !isInUse:
                await UsePrinterAsync(printer);
                break;
            default:
                FoundPanel.ItemsSource = printers;
                CardPrinter.IsExpanded = true;
                UpdateUi();
                if (_isWizardOpen) break; // They are on its page

                ScrollTo(FoundPanel, 12); // With some space under the last one: otherwise it would look cut
                ShowMessage(MessageKind.Info, printers.Count == 1
                    ? "Trovata una stampante: per usarla premi il suo nome nella scheda «Stampante»."
                    : $"Trovate {printers.Count} stampanti: scegli quale usare nella scheda «Stampante».", isLasting: true);
                break;
        }
    }

    private async Task UsePrinterAsync(FoundPrinter printer)
    {
        FoundPanel.ItemsSource = null;
        TxtAddress.Text = printer.Address.ToString();
        await RetryConnectionAsync();
        bool isUsed = _session.Address == printer.Address && _session.Status.Link == PrinterLink.Ready;
        if (isUsed && !IsMessageShown) ShowMessage(MessageKind.Success, $"Stampante collegata: {printer}.");
    }

    /// <summary>Brings the user to the box of the address, unless he is already writing something.</summary>
    private void AskAddress()
    {
        CardPrinter.IsExpanded = true;
        CardPrinter.UpdateLayout();
        if (Keyboard.FocusedElement is TextBox) return;

        TxtAddress.Focus();
        TxtAddress.SelectAll();
    }

    private async void BtnFindPrinter_Click(object sender, RoutedEventArgs e) => await FindPrinterAsync();

    private async void BtnFoundPrinter_Click(object sender, RoutedEventArgs e) =>
        await UsePrinterAsync((FoundPrinter)((Button)sender).Content);

    #endregion

    #region Configuration

    /// <summary>
    /// What has been found is shown at once. The report, with the parts of the configuration it comes from, stays in a file: it is what
    /// is needed to find out why a printer does something unexpected.
    /// </summary>
    private async Task CheckPrinterAsync()
    {
        if (!await ReadPrinterAsync()) return;

        PrinterReport report = _report!;
        bool isWanted = await ConfirmAsync(
            report.HasProblems ? "La stampante non è adatta alla penna, per ora" : "La stampante va bene per la penna",
            "", "Copia il rapporto", declineText: "Chiudi", findings: report.Findings);
        if (isWanted) CopyReport();
    }

    /// <returns>Whether the printer has answered: what it has said is in the report.</returns>
    private async Task<bool> ReadPrinterAsync()
    {
        PrinterReport? report = null;
        await RunAsync(() => _session.CheckPrinterAsync(_settings, found => report = found));
        if (report == null) return false;

        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        _report = report;
        _reportText = report.Write(
            $"SparkX Pen Plotter Studio {version}, controllo del {DateTime.Now:dd/MM/yyyy HH:mm}, stampante {_session.Address}");
        _isReportSaved = SaveReport(_reportText);
        return true;
    }

    private void CopyReport()
    {
        try
        {
            Clipboard.SetText(_reportText);
            ShowMessage(MessageKind.Success, "Rapporto copiato, con le parti della configurazione che riguardano la penna.");
        }
        catch (ExternalException) // Another program is using the clipboard
        {
            ShowMessage(MessageKind.Warning, _isReportSaved
                ? $"Gli appunti di Windows sono occupati. Il rapporto è anche in {ReportFile}"
                : "Gli appunti di Windows sono occupati: riprova.");
        }
    }

    private static string ReportFile => Path.Combine(DataFolder.Path, "controllo_stampante.txt");

    private static bool SaveReport(string text)
    {
        try
        {
            Directory.CreateDirectory(DataFolder.Path);
            File.WriteAllText(ReportFile, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async void BtnCheckPrinter_Click(object sender, RoutedEventArgs e) => await CheckPrinterAsync();

    private async Task PreparePlotterAsync()
    {
        bool isConfirmed = await ConfirmAsync(
            "Preparare la stampante per la penna?",
            "La Home Z non scenderà più a toccare il piatto, perché schiaccerebbe la penna, e il sensore del filamento non fermerà i disegni. " +
            "La stampante rifiuterà le stampe 3D, il livellamento e la Home chiesti dal suo schermo o da altri programmi.\n\n" +
            "Una copia della configurazione originale resta sulla stampante: «Ripristina stampa 3D» la rimette com'era. " +
            "Klipper si riavvia: di solito bastano 10-15 secondi.",
            "Prepara plotter");
        if (isConfirmed) await RunAsync(() => _session.SwitchModeAsync(PrinterHardwareMode.PenPlotter));
    }

    private async void BtnPreparePlotter_Click(object sender, RoutedEventArgs e) => await PreparePlotterAsync();

    private async void BtnRestorePrinting_Click(object sender, RoutedEventArgs e)
    {
        bool isConfirmed = await ConfirmAsync(
            "Ripristinare la stampa 3D?",
            "Togli prima la penna: la Home Z della stampa 3D scende fino a toccare il piatto.\n\n" +
            "Anche il sensore del filamento torna a fermare le stampe. Klipper si riavvia: di solito bastano 10-15 secondi.",
            "Ho tolto la penna: ripristina", isDangerous: true);
        if (isConfirmed) await RunAsync(() => _session.SwitchModeAsync(PrinterHardwareMode.ThreeDPrinting));
    }

    private void BtnAcceptMode_Click(object sender, RoutedEventArgs e) => _session.AcceptUnknownMode();

    private async void BtnRestartKlipper_Click(object sender, RoutedEventArgs e) => await RunAsync(_session.RestartKlipperAsync);

    #endregion

    /// <summary>Never waits for anything, except when a click made by mistake would ruin a 3D print.</summary>
    private async void BtnEmergencyStop_Click(object sender, RoutedEventArgs e)
    {
        Answer(false);
        PrinterStateInfo status = _session.Status;
        bool isOthersJob = status.Link == PrinterLink.Ready && status.IsBusy && !PlotJob.IsPlotFile(status.Filename);
        if (isOthersJob && !await ConfirmAsync(
            "Arrestare subito la stampante?",
            $"Sta eseguendo {status.Filename}, che non è stato avviato da questo programma. Dopo l'arresto non si potrà riprendere.",
            "Arresta"))
        {
            return;
        }
        await RunAsync(_session.EmergencyStopAsync);
    }
}
