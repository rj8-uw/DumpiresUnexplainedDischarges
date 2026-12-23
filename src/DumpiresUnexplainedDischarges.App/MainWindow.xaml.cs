using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DumpiresUnexplainedDischarges.Core;
using DumpiresUnexplainedDischarges.Skyline;

namespace DumpiresUnexplainedDischarges.App;

public partial class MainWindow : Window
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
    private readonly string[] _args;
    private ToolSettings _settings;
    private readonly Dictionary<string, Func<object?>> _readers = new();
    private CancellationTokenSource? _cts;

    private static string DefaultParamsFile =>
        Path.Combine(AppContext.BaseDirectory, "dia-umpire-se-default.params");

    // Parameters shown on the Parameters tab: (property, label, help, advanced). Paths are set by the run.
    private static readonly (string Prop, string Label, string Help, bool Advanced)[] Params =
    {
        ("NamePrefix", "Molecule name prefix", "Prefix of every feature's molecule name; empty = run name.", false),
        ("ExcludeCharge1", "Exclude charge 1", "Drop singly charged features (and the fragments-below-precursor filter).", false),
        ("MinPeaks", "Min fragment peaks", "Spectra with fewer peaks (after the intensity floor) are dropped.", false),
        ("MaxPeaks", "Max fragment peaks", "Peaks kept per spectrum in the blib (0 = all).", false),
        ("MinIntensity", "Peak intensity floor", "Fraction of the base peak; smaller peaks are dropped (0 = off).", false),
        ("DotpMin", "Peptide match dotp", "Stage 2: a feature matching an identified peptide spectrum this well is removed.", false),
        ("MinMs1Dotp", "Min MS1 idotp", "Stage 3: Hardklor/Bullseye features below this isotope dot product are not used.", false),
        ("PeptideIdotpMin", "Peptide idotp for exclusion", "Stage 3: identified precursors used to exclude MS1 features.", false),
        ("KeepOriginals", "Keep original features", "Keep the DIA-Umpire entry next to its MS1-assigned copies.", false),

        ("FragBelowPrecursorPct", "Fragments below precursor (%)", "Stage 1: drop spectra with at least this % of fragments below the precursor m/z (0 = off; only with Exclude charge 1).", true),
        ("DeisotopeFragments", "Deisotope fragments", "Suppress C13 isotope peaks before choosing peaks.", true),
        ("DeisotopeIntTol", "Deisotope intensity tolerance", "Allowed deviation from the expected M+1/M+2 ratio.", true),
        ("DeisotopeMzPpm", "Deisotope m/z tolerance (ppm)", "", true),
        ("SplitAboveBelow", "Split peak budget above/below precursor", "", true),
        ("KeepY1Ions", "Keep y1 ions", "", true),
        ("KeepY2Ions", "Keep y2 ions", "", true),
        ("KeepIonLadders", "Keep ion ladders", "", true),
        ("IonLadderMinInt", "Ion ladder min intensity", "Fraction of base peak.", true),
        ("KeepB2A2Pairs", "Keep b2/a2 pairs", "", true),
        ("B2A2MaxIntRatio", "b2/a2 max intensity ratio", "", true),
        ("LadderMzPpm", "Keeper m/z tolerance (ppm)", "", true),
        ("DedupScope", "Stage 1 dedup scope", "group = within each GPF run (recommended); all = across runs.", true),
        ("RtClusterWindow", "Stage 1 RT window (min)", "", true),
        ("DotpThreshold", "Stage 1 duplicate dotp", "", true),
        ("DotpBinWidth", "Stage 1 bin width (m/z)", "", true),
        ("MergeRtTol", "Stage 2 peptide match RT (min)", "", true),
        ("MzTol", "Stage 2 fragment bin width (m/z)", "", true),
        ("DedupRtTol", "Stage 2 feature dedup RT (min)", "", true),
        ("DedupMzTol", "Stage 2 feature dedup bin width (m/z)", "", true),
        ("DedupDotpMin", "Stage 2 feature dedup dotp", "", true),
        ("AssignRtTol", "Stage 3 MS1 assignment RT (min)", "", true),
        ("MinMs1Area", "Min MS1 area", "", true),
        ("Ms1DedupMzTolPpm", "GPF-overlap MS1 dedup (ppm)", "0 = off.", true),
        ("Ms1DedupRtTolMin", "GPF-overlap MS1 dedup RT (min)", "", true),
        ("PeptideMzTol", "Peptide exclusion m/z (Da)", "", true),
        ("PeptideRtTol", "Peptide exclusion RT (min)", "", true),
    };

    /// <summary>The tool's version (Directory.Build.props), shown in the title bar and the log.</summary>
    public static string ToolVersion =>
        typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";

    public MainWindow(string[] args)
    {
        _args = args;
        InitializeComponent();
        Title += " " + ToolVersion;
        _settings = ToolSettings.Load();
        BuildForms();
        if (args.Length == 0 || string.IsNullOrEmpty(args[0]))
            StatusText.Text = "Started outside Skyline: launch it from Skyline's Tools menu to run.";
    }

    // ── form building ──────────────────────────────────────────────────────
    private void BuildForms()
    {
        _readers.Clear();
        RunPanel.Children.Clear();
        ParamPanel.Children.Clear();
        ImportPanel.Children.Clear();
        BuildImportTab();

        Header(RunPanel, "Inputs (saved documents; they do not need to be open)");
        PathRow(RunPanel, "DIA-NN document", () => _settings.DiannInput, v => _settings.DiannInput = v, folder: false,
                "The document made by DIA-NN Search (.sky), or a peptide library exported from it (.blib).",
                "Skyline document or library (*.sky;*.blib)|*.sky;*.blib|All files (*.*)|*.*");
        PathRow(RunPanel, "MS1 Feature Detection document", () => _settings.FeatureInput, v => _settings.FeatureInput = v, folder: false,
                "The document made by Feature Detection (.sky), or its MS1 feature report (.csv: Precursor Mz, Precursor Charge, Best Retention Time, ...). " +
                "The GPF data files come from this document (else from the DIA-NN document).",
                "Skyline document or report (*.sky;*.csv)|*.sky;*.csv|All files (*.*)|*.*");

        Header(RunPanel, "Output");
        PathRow(RunPanel, "Output folder", () => _settings.OutputFolder, v => _settings.OutputFolder = v, folder: true,
                "Empty = <MS1 Feature Detection document folder>\\unidentified_features");
        TextRow(RunPanel, "Run name", () => _settings.RunName, v => _settings.RunName = v, "Prefix of every output file (a trailing _ is dropped); empty = DIA-NN document name (without _peptides).");
        CheckRow(RunPanel, "Write the iso-center mzML (window-centre precursors, for Comet)", () => _settings.WriteIsoCenterMzml, v => _settings.WriteIsoCenterMzml = v);
        CheckRow(RunPanel, "Write Stage 1-2 diagnostic reports (large CSVs)", () => _settings.WriteDiagnosticReports, v => _settings.WriteDiagnosticReports = v);

        Header(RunPanel, "DIA-Umpire");
        PathRow(RunPanel, "Params file", () => _settings.DiaUmpireParams, v => _settings.DiaUmpireParams = v, folder: false,
                $"Empty = the tool's default ({Path.GetFileName(DefaultParamsFile)})");

        Header(RunPanel, "Isolation windows");
        PathRow(RunPanel, "Windows CSV", () => _settings.IsolationWindowsCsv, v => _settings.IsolationWindowsCsv = v, folder: false,
                "Empty = read from the GPF data files (recommended). Two columns: start,end.");
        TextRow(RunPanel, "Edge extension (m/z)", () => _settings.WindowEdgeExtension.ToString(CI),
                v => _settings.WindowEdgeExtension = double.Parse(v, CI), "Added below the lowest and above the highest window (data-file windows only).");

        Header(RunPanel, "What Run does");
        RunPanel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 0, 0, 8),
            Text = "1. Exports the peptide library (as Skyline's Export Spectral Library) and the peptide precursors from the DIA-NN document, " +
                   "and the MS1 features from the MS1 Feature Detection document (SkylineCmd; the documents are read, never changed - save them first).\n" +
                   "2. Reads the isolation windows from the GPF data files.\n" +
                   "3. Runs DIA-Umpire (ProteoWizard, Skyline's msconvert) on each GPF file; earlier output made with the same params file is reused.\n" +
                   "4. Stage 1: removes duplicate pseudo-spectra. Stage 2: removes features matching identified peptides. " +
                   "Stage 3: assigns Hardklor/Bullseye MS1 precursors (Feature Detection molecules) and writes the feature blib and mzML.",
        });

        var main = new StackPanel();
        var adv = new StackPanel();
        Header(main, "Main parameters");
        foreach (var p in Params)
            ParamRow(p.Advanced ? adv : main, p.Prop, p.Label, p.Help);
        ParamPanel.Children.Add(main);
        ParamPanel.Children.Add(new Expander { Header = "Advanced settings", Content = adv, IsExpanded = false, Margin = new Thickness(0, 12, 0, 0) });
    }

    private void BuildImportTab()
    {
        var im = _settings.Import;
        string Num(double v) => v.ToString("R", CI);
        double D(string v) => double.Parse(v, CI);
        int I(string v) => int.Parse(v, CI);

        Header(ImportPanel, "Skyline document");
        CheckRow(ImportPanel, "Set up the open Skyline document and import the GPF files as one replicate", () => im.Enabled, v => im.Enabled = v);
        PathRow(ImportPanel, "Save the document as", () => im.DocumentPath, v => im.DocumentPath = v, folder: false,
                "Empty = <output folder>\\<run name>_GPF_features.sky. The open document must be blank (File > New); Run saves it under this name.",
                "Skyline document (*.sky)|*.sky", save: true);
        TextRow(ImportPanel, "Replicate name", () => im.ReplicateName, v => im.ReplicateName = v, "All GPF files are imported into this one replicate.");

        Header(ImportPanel, "Transition settings (defaults = the Nov2026 curated feature document)");
        TextRow(ImportPanel, "Instrument min m/z", () => Num(im.MinMz), v => im.MinMz = D(v), "Transition Settings > Instrument.");
        TextRow(ImportPanel, "Instrument max m/z", () => Num(im.MaxMz), v => im.MaxMz = D(v));
        TextRow(ImportPanel, "Library ions per molecule", () => im.LibraryIons.ToString(CI), v => im.LibraryIons = I(v),
                "Transition Settings > Library: the most intense library peaks, from filtered product ions (start ion 3, end last ion).");
        TextRow(ImportPanel, "Min library ions", () => im.MinLibraryIons.ToString(CI), v => im.MinLibraryIons = I(v), "Molecules with fewer matching peaks are not added.");
        TextRow(ImportPanel, "Ion match tolerance (m/z)", () => Num(im.IonMatchTolMz), v => im.IonMatchTolMz = D(v));
        TextRow(ImportPanel, "Precursor isotope peaks", () => im.PrecursorIsotopes.ToString(CI), v => im.PrecursorIsotopes = I(v),
                "Transition Settings > Full-Scan > MS1 filtering, Count (Skyline's M-1 setting is kept as it is).");
        TextRow(ImportPanel, "MS1 mass accuracy (ppm)", () => Num(im.Ms1Ppm), v => im.Ms1Ppm = D(v), "Centroided.");
        TextRow(ImportPanel, "MS/MS mass accuracy (ppm)", () => Num(im.Ms2Ppm), v => im.Ms2Ppm = D(v), "Centroided; DIA, isolation scheme Results only.");
        TextRow(ImportPanel, "Retention time window (min)", () => Num(im.RtWindowMin), v => im.RtWindowMin = D(v), "Chromatograms within this many minutes of the library spectrum (MS/MS IDs).");

        Header(ImportPanel, "What happens");
        ImportPanel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 0, 0, 8),
            Text = "At Run: the open (blank) document is saved under the name above with these settings.\n" +
                   "After the run: the feature blib is added as the document's library and the tool adds its molecules with Skyline's " +
                   "Library Explorer > Add All (about a minute; do not click in Skyline meanwhile). If that fails, it asks you to click Add All yourself. " +
                   "Then it imports the GPF files as one replicate and saves the document.",
        });
    }

    private static void Header(Panel panel, string text) =>
        panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.MidnightBlue, Margin = new Thickness(0, 10, 0, 4) });

    private Grid Row(Panel panel, string label, string help)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = help.Length > 0 ? help : null };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(g);
        if (help.Length > 0)
            panel.Children.Add(new TextBlock { Text = help, Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11, Margin = new Thickness(250, 0, 0, 4), TextWrapping = TextWrapping.Wrap });
        return g;
    }

    private void TextRow(Panel panel, string label, Func<string> get, Action<string> set, string help = "")
    {
        var g = Row(panel, label, help);
        var tb = new TextBox { Text = get(), Margin = new Thickness(4, 0, 0, 0) };
        Grid.SetColumn(tb, 1); g.Children.Add(tb);
        _readers[label] = () => { set(tb.Text.Trim()); return null; };
    }

    private void CheckRow(Panel panel, string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(0, 3, 0, 3) };
        panel.Children.Add(cb);
        _readers[label] = () => { set(cb.IsChecked == true); return null; };
    }

    private void PathRow(Panel panel, string label, Func<string> get, Action<string> set, bool folder, string help, string filter = "", bool save = false)
    {
        var g = Row(panel, label, help);
        var tb = new TextBox { Text = get(), Margin = new Thickness(4, 0, 4, 0) };
        Grid.SetColumn(tb, 1); g.Children.Add(tb);
        var b = new Button { Content = "Browse...", Padding = new Thickness(8, 1, 8, 1) };
        b.Click += (_, _) =>
        {
            if (folder)
            {
                var d = new OpenFolderDialog();
                if (d.ShowDialog(this) == true) tb.Text = d.FolderName;
            }
            else if (save)
            {
                var d = new SaveFileDialog { Filter = filter, OverwritePrompt = true };
                if (tb.Text.Length > 0 && Directory.Exists(Path.GetDirectoryName(tb.Text))) { d.InitialDirectory = Path.GetDirectoryName(tb.Text); d.FileName = Path.GetFileName(tb.Text); }
                if (d.ShowDialog(this) == true) tb.Text = d.FileName;
            }
            else
            {
                var d = new OpenFileDialog { Filter = filter.Length > 0 ? filter : "All files (*.*)|*.*" };
                if (File.Exists(tb.Text)) d.InitialDirectory = Path.GetDirectoryName(tb.Text);
                if (d.ShowDialog(this) == true) tb.Text = d.FileName;
            }
        };
        Grid.SetColumn(b, 2); g.Children.Add(b);
        _readers[label] = () => { set(tb.Text.Trim()); return null; };
    }

    private void ParamRow(Panel panel, string prop, string label, string help)
    {
        PropertyInfo pi = typeof(FeatureMakerSettings).GetProperty(prop)!;
        object? value = pi.GetValue(_settings.Algorithm);
        if (pi.PropertyType == typeof(bool))
        {
            var cb = new CheckBox { Content = label, IsChecked = (bool)value!, Margin = new Thickness(0, 3, 0, 3), ToolTip = help.Length > 0 ? help : null };
            panel.Children.Add(cb);
            _readers[prop] = () => { pi.SetValue(_settings.Algorithm, cb.IsChecked == true); return null; };
            return;
        }
        var g = Row(panel, label, help);
        string text = value switch { double d => d.ToString("R", CI), int i => i.ToString(CI), _ => value?.ToString() ?? "" };
        var tb = new TextBox { Text = text, Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0) };
        Grid.SetColumn(tb, 1); g.Children.Add(tb);
        _readers[prop] = () =>
        {
            string t = tb.Text.Trim();
            object v = pi.PropertyType == typeof(int) ? int.Parse(t, CI)
                     : pi.PropertyType == typeof(double) ? double.Parse(t, CI) : t;
            pi.SetValue(_settings.Algorithm, v);
            return null;
        };
    }

    /// <summary>Copy the form into _settings; throws FormatException with the field name.</summary>
    private void ReadForm()
    {
        foreach (var (name, read) in _readers)
        {
            try { read(); }
            catch (FormatException) { throw new FormatException($"'{name}' is not a valid number."); }
        }
    }

    // ── actions ────────────────────────────────────────────────────────────
    private async void OnRun(object sender, RoutedEventArgs e)
    {
        try { ReadForm(); _settings.Save(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); return; }
        if (_args.Length == 0 || string.IsNullOrEmpty(_args[0]))
        {
            MessageBox.Show(this, "Launch the tool from Skyline's Tools menu (it uses that Skyline's SkylineCmd and msconvert).", Title);
            return;
        }

        RunButton.IsEnabled = false; CancelButton.IsEnabled = true;
        MainTabs.SelectedItem = LogTab;
        LogBox.Clear();
        Log($"{Title}, run started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var settings = _settings;
        try
        {
            ProgressText.Text = "Running ...";
            var session = SkylineSession.FromArguments(_args, timeoutMs: 15000);
            var wf = new ToolWorkflow(session, m => Dispatcher.BeginInvoke(() => Log(m)));
            var plan = await Task.Run(() => wf.Prepare(settings, DefaultParamsFile), token);
            var im = settings.Import;
            string docPath = im.ResolveDocumentPath(plan.OutputFolder, plan.RunName);
            if (im.Enabled && File.Exists(docPath)
                && MessageBox.Show(this, $"{docPath} exists. Replace it with the open document?", Title, MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            {
                ProgressText.Text = "Not run.";
                return;
            }
            bool AskAddAll(string msg) => Dispatcher.Invoke(() =>
            {
                Activate();
                return MessageBox.Show(this, msg, Title + ": Add All in Skyline", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
            });
            await Task.Run(() =>
            {
                if (im.Enabled) wf.SetUpDocument(im, docPath);
                wf.Run(settings, plan, token);
                if (im.Enabled)
                {
                    Dispatcher.Invoke(() => ProgressText.Text = "Skyline import ...");
                    wf.ImportFeatures(im, docPath, DocumentWorkflow.FeatureBlibPath(plan), plan.RunName + "_unknown_features",
                                      plan.DataFiles, AskAddAll, token);
                }
            }, token);
            ProgressText.Text = "Done.";
        }
        catch (OperationCanceledException)
        {
            Log("Cancelled.");
            ProgressText.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
            ProgressText.Text = "Failed - see the log.";
            if (ex.Message.Contains("dialog is open", StringComparison.OrdinalIgnoreCase))
                Log("Skyline is busy (a dialog or import is open). Wait for it to finish, then Run again.");
        }
        finally
        {
            RunButton.IsEnabled = true; CancelButton.IsEnabled = false;
            _cts.Dispose(); _cts = null;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        ProgressText.Text = "Cancelling ...";
    }

    private void OnDefaults(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Reset every setting to the default?", Title, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _settings = new ToolSettings();
        _settings.Save();
        BuildForms();
    }

    private void Log(string message)
    {
        LogBox.AppendText(message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }
}
