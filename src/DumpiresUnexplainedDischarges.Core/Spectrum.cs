namespace DumpiresUnexplainedDischarges.Core;

/// <summary>One DIA-Umpire pseudo-MS2 spectrum (Python: class Spectrum).</summary>
public sealed class Spectrum
{
    public const int DefaultCharge = 2;

    public string SourceFile { get; }
    public int ScanId { get; }
    public double PrecursorMz { get; }
    public int Charge { get; }
    public bool ChargeIsObserved { get; }
    public double RetentionTime { get; }          // minutes
    public double[] Mz { get; set; }
    public double[] Intensity { get; set; }
    public string Title { get; }
    /// <summary>1-3 = DIA-Umpire Q1-Q3, 4 = unknown.</summary>
    public int QTier { get; }

    private Dictionary<int, double>? _binVector;
    private double _binWidth = double.NaN;

    public Spectrum(string sourceFile, int scanId, double precursorMz, int charge, double retentionTime,
                    double[] mz, double[] intensity, string title = "", bool chargeIsObserved = false,
                    int? qTier = null)
    {
        SourceFile = sourceFile;
        ScanId = scanId;
        PrecursorMz = precursorMz;
        Charge = charge;
        ChargeIsObserved = chargeIsObserved;
        RetentionTime = retentionTime;
        Mz = mz;
        Intensity = intensity;
        Title = title;
        // Per-spectrum tier (ProteoWizard DIA-Umpire) wins over the _Q1/_Q2/_Q3 file name (Java SE).
        QTier = qTier is >= 1 and <= 3 ? qTier.Value : DiaUmpireFiles.QTier(sourceFile);
    }

    /// <summary>Sum of intensities in array order (matches Python's sum()).</summary>
    public double Tic
    {
        get
        {
            double s = 0;
            foreach (double v in Intensity) s += v;
            return s;
        }
    }

    public int NPeaks => Mz.Length;

    public Dictionary<int, double> BinVector(double binWidth)
    {
        if (_binVector == null || _binWidth != binWidth)
        {
            _binVector = SpectrumMath.MakeBinVector(Mz, Intensity, binWidth);
            _binWidth = binWidth;
        }
        return _binVector;
    }
}
