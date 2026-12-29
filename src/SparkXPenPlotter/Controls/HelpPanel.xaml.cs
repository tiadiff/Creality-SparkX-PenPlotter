using System.Windows;
using System.Windows.Controls;

namespace SparkXPenPlotter.Controls;

/// <summary>The guide seen over the window: the four steps, the keys and what to do when something goes wrong.</summary>
public partial class HelpPanel : UserControl
{
    private sealed record Step(int Number, string Name, string Text);

    private sealed record Entry(string Keys, string Text);

    private static readonly Step[] AllSteps =
    {
        new(1, "Disegno", "Apri un disegno SVG o DXF o un'immagine, scrivi un testo, oppure prova uno degli esempi nel menu accanto ad " +
            "«Apri file». Scegli la punta, il foglio, la dimensione e le copie: il disegno si sposta trascinandolo sull'anteprima."),
        new(2, "Stampante", "Collegala e premi «Controlla la stampante»: legge soltanto, e dice se va bene per la penna. Poi «Prepara plotter»: " +
            "da quel momento la Home dell'asse Z non scende più a toccare il piatto."),
        new(3, "Penna", "Fissa bene il foglio, perché il piatto si muove avanti e indietro, e monta la penna. Azzera gli assi, abbassa la punta " +
            "finché sfiora la carta e premi «Registra contatto»: l'altezza resta valida anche quando la stampante spegne i motori. " +
            "La prima volta azzera gli assi senza penna: Z non deve mai scendere."),
        new(4, "Disegna", "«Contorno» e «Prova in aria» fanno vedere dove verrà il disegno senza toccare la carta. Poi si parte: pressione e " +
            "velocità si correggono anche durante il lavoro. Se il foglio è ben piano, le «Alzate corte» fra le impostazioni avanzate " +
            "accorciano i disegni fatti di molti tratti."),
        new(5, "Per tornare a stampare in 3D", "Togli la penna e premi «Ripristina stampa 3D» nella scheda della stampante.")
    };

    private static readonly Entry[] AllShortcuts =
    {
        new("Ctrl + O", "Apre un file. Si può anche trascinarlo sulla finestra."),
        new("Ctrl + S", "Salva il G-Code, oppure il disegno come SVG o PNG."),
        new("Ctrl + G", "Apre la procedura guidata, dal punto in cui era. Premuto di nuovo la chiude."),
        new("F1", "Apre e chiude questa guida."),
        new("Esc", "Chiude messaggi e domande, ferma la simulazione."),
        new("← ↑ ↓ →", "Muovono la penna, dopo un clic nel riquadro «Sposta»."),
        new("Pag ↑  Pag ↓", "Nello stesso riquadro, alzano e abbassano la penna."),
        new("Rotella", "Ingrandisce l'anteprima. Trascinando si sposta la vista."),
        new("Doppio clic", "Sull'anteprima: di nuovo tutto il piatto.")
    };

    private static readonly Entry[] AllRemedies =
    {
        new("Interrompi", "Ferma il disegno e solleva la penna. Lascia il foglio dov'è: si riprende da dove si è fermato."),
        new("Arresto di emergenza", "Ferma tutto all'istante, anche i motori. Dopo servono «Riavvia Klipper», gli assi da azzerare e il contatto " +
            "da registrare di nuovo."),
        new("Qualcosa non torna", "«Controlla la stampante» rilegge com'è messa e dice che cosa fare. Il rapporto si può copiare per chiedere " +
            "aiuto.")
    };

    public HelpPanel()
    {
        InitializeComponent();
        Steps.ItemsSource = AllSteps;
        Shortcuts.ItemsSource = AllShortcuts;
        Remedies.ItemsSource = AllRemedies;
        TxtVersion.Text = $"Versione {typeof(HelpPanel).Assembly.GetName().Version?.ToString(3)}";
    }

    /// <summary>The user has read enough.</summary>
    public event EventHandler? Closed;

    /// <summary>The user wants the whole guide, which is a document.</summary>
    public event EventHandler? ManualRequested;

    public bool HasManual
    {
        set => BtnManual.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Enter closes it.</summary>
    public void TakeFocus() => BtnCloseHelp.Focus();

    private void BtnCloseHelp_Click(object sender, RoutedEventArgs e) => Closed?.Invoke(this, EventArgs.Empty);

    private void BtnManual_Click(object sender, RoutedEventArgs e) => ManualRequested?.Invoke(this, EventArgs.Empty);
}
