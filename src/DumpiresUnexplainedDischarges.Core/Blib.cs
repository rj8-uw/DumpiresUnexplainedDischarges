using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>BiblioSpec (.blib) reading/writing shared by all stages.</summary>
public static class Blib
{
    public const string Schema = @"
CREATE TABLE IF NOT EXISTS LibInfo (
    libLSID TEXT, createTime TEXT, numSpecs INTEGER,
    majorVersion INTEGER, minorVersion INTEGER
);
CREATE TABLE IF NOT EXISTS SpectrumSourceFiles (
    id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
    fileName VARCHAR(512), idFileName VARCHAR(512),
    cutoffScore REAL, workflowType TINYINT
);
CREATE TABLE IF NOT EXISTS ScoreTypes (
    id INTEGER PRIMARY KEY, scoreType VARCHAR(128), probabilityType VARCHAR(128)
);
CREATE TABLE IF NOT EXISTS IonMobilityTypes (
    id INTEGER PRIMARY KEY, ionMobilityType VARCHAR(128)
);
CREATE TABLE IF NOT EXISTS RefSpectra (
    id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
    peptideSeq VARCHAR(150), precursorMZ REAL, precursorCharge INTEGER,
    peptideModSeq VARCHAR(200), prevAA CHAR(1), nextAA CHAR(1), copies INTEGER,
    numPeaks INTEGER, ionMobility REAL, collisionalCrossSectionSqA REAL,
    ionMobilityHighEnergyOffset REAL, ionMobilityType TINYINT,
    retentionTime REAL, startTime REAL, endTime REAL, totalIonCurrent REAL,
    moleculeName VARCHAR(128), chemicalFormula VARCHAR(128),
    precursorAdduct VARCHAR(128), inchiKey VARCHAR(128), otherKeys VARCHAR(128),
    fileID INTEGER, SpecIDinFile VARCHAR(256), score REAL, scoreType TINYINT
);
CREATE TABLE IF NOT EXISTS RefSpectraPeaks (
    RefSpectraID INTEGER NOT NULL, peakMZ BLOB NOT NULL, peakIntensity BLOB NOT NULL
);
CREATE TABLE IF NOT EXISTS RetentionTimes (
    RefSpectraID INTEGER NOT NULL,
    SpectrumSourceID INTEGER, ionMobilityValue REAL, ionMobilityType INTEGER,
    ionMobilityHighEnergyOffset REAL, retentionTime REAL,
    startTime REAL, endTime REAL, bestSpectrum INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS idxMolecule   ON RefSpectra      (moleculeName, precursorCharge);
CREATE INDEX IF NOT EXISTS idxPrecMz     ON RefSpectra      (precursorMZ,  precursorCharge);
CREATE INDEX IF NOT EXISTS idxRefIdPeaks ON RefSpectraPeaks (RefSpectraID);
INSERT OR IGNORE INTO ScoreTypes (id, scoreType, probabilityType) VALUES
    (0, 'UNKNOWN', 'NOT_A_PROBABILITY_VALUE'),
    (19, 'GENERIC Q-VALUE', 'PROBABILITY_THAT_IDENTIFICATION_IS_INCORRECT');
INSERT OR IGNORE INTO IonMobilityTypes (id, ionMobilityType) VALUES
    (0, 'none'), (1, 'driftTime(msec)'), (2, 'inverseK0(Vsec/cm^2)'), (3, 'compensation(V)');
";

    /// <summary>Connection without pooling, so the library file is not held open after Dispose.</summary>
    public static SqliteConnection Open(string path, bool readOnly)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        };
        var con = new SqliteConnection(cs.ToString());
        con.Open();
        return con;
    }

    /// <summary>m/z as float64, intensity as float32, each zlib-compressed when that is smaller.</summary>
    public static (byte[] Mz, byte[] Intensity) PackPeaks(IReadOnlyList<double> mz, IReadOnlyList<double> intensity, bool compress)
    {
        var mzb = new byte[mz.Count * 8];
        for (int i = 0; i < mz.Count; i++) BinaryPrimitives.WriteDoubleLittleEndian(mzb.AsSpan(i * 8), mz[i]);
        var inb = new byte[intensity.Count * 4];
        for (int i = 0; i < intensity.Count; i++) BinaryPrimitives.WriteSingleLittleEndian(inb.AsSpan(i * 4), (float)intensity[i]);
        if (!compress) return (mzb, inb);
        return (Deflate(mzb), Deflate(inb));
    }

    // A blob whose length equals numPeaks*size is read as uncompressed (Skyline's rule), so a
    // compressed blob that is not smaller must be stored raw.
    private static byte[] Deflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        byte[] c = ms.ToArray();
        return c.Length < raw.Length ? c : raw;
    }

    /// <summary>Decode peak blobs (raw when length == numPeaks*size, else zlib). Empty arrays on failure.</summary>
    public static (double[] Mz, double[] Intensity) DecodePeaks(byte[] mzBlob, byte[] intBlob, int numPeaks)
    {
        try
        {
            byte[] m = mzBlob.Length == numPeaks * 8 ? mzBlob : MzmlReader.Inflate(mzBlob);
            byte[] t = intBlob.Length == numPeaks * 4 ? intBlob : MzmlReader.Inflate(intBlob);
            if (m.Length < numPeaks * 8 || t.Length < numPeaks * 4) return (Array.Empty<double>(), Array.Empty<double>());
            var mz = new double[numPeaks]; var it = new double[numPeaks];
            for (int i = 0; i < numPeaks; i++)
            {
                mz[i] = BinaryPrimitives.ReadDoubleLittleEndian(m.AsSpan(i * 8, 8));
                it[i] = BinaryPrimitives.ReadSingleLittleEndian(t.AsSpan(i * 4, 4));
            }
            return (mz, it);
        }
        catch (InvalidDataException)
        {
            return (Array.Empty<double>(), Array.Empty<double>());
        }
    }

    /// <summary>Adduct string of the Stage 1 blib (Python: _adduct_from_charge_dumpire).</summary>
    public static string AdductDumpire(int charge) => charge == 1 ? "[M+H]+" : $"[M+{charge}H]{charge}+";

    /// <summary>Stage 1 molecule name: prefix_mz(4dp)_zN_stem_scan (Python: write_feature_blib).</summary>
    public static string FeatureName(string prefix, Spectrum s) =>
        $"{prefix.TrimEnd('_')}_{PyNumber.Fixed(s.PrecursorMz, 4)}_z{s.Charge}_{Path.GetFileNameWithoutExtension(s.SourceFile)}_{s.ScanId}";

    /// <summary>Write the Stage 1 feature blib (Python: write_feature_blib). RefSpectra ids are 1..n in order.</summary>
    public static (int Written, PeakSelectionStats Stats) WriteFeatureBlib(
        IReadOnlyList<Spectrum> spectra, string path, string namePrefix, FeatureMakerSettings s, bool compress = true)
    {
        namePrefix = namePrefix.TrimEnd('_'); // names join it with "_": a trailing "_" would give "__"
        if (File.Exists(path)) File.Delete(path);
        var stats = new PeakSelectionStats();
        using var con = Open(path, readOnly: false);
        using (var cmd = con.CreateCommand()) { cmd.CommandText = Schema; cmd.ExecuteNonQuery(); }
        using var tx = con.BeginTransaction();

        var fileIds = new Dictionary<string, long>(StringComparer.Ordinal);
        using var insFile = Cmd(con, tx, "INSERT INTO SpectrumSourceFiles (fileName, idFileName, cutoffScore, workflowType) VALUES ($f,$f,0,1); SELECT last_insert_rowid();", "$f");
        using var insRef = Cmd(con, tx, @"INSERT INTO RefSpectra (
                peptideSeq, precursorMZ, precursorCharge, peptideModSeq, prevAA, nextAA, copies, numPeaks,
                ionMobility, collisionalCrossSectionSqA, ionMobilityHighEnergyOffset, ionMobilityType,
                retentionTime, startTime, endTime, totalIonCurrent, moleculeName, chemicalFormula,
                precursorAdduct, inchiKey, otherKeys, fileID, SpecIDinFile, score, scoreType)
            VALUES ('',$mz,$z,'','','',1,$n,NULL,NULL,NULL,0,$rt,NULL,NULL,$tic,$name,'',$adduct,'','',$fid,$sid,0,0);
            SELECT last_insert_rowid();", "$mz", "$z", "$n", "$rt", "$tic", "$name", "$adduct", "$fid", "$sid");
        using var insPeaks = Cmd(con, tx, "INSERT INTO RefSpectraPeaks (RefSpectraID, peakMZ, peakIntensity) VALUES ($id,$m,$i)", "$id", "$m", "$i");
        using var insRt = Cmd(con, tx, "INSERT INTO RetentionTimes (RefSpectraID, SpectrumSourceID, retentionTime, bestSpectrum) VALUES ($id,$fid,$rt,1)", "$id", "$fid", "$rt");

        int written = 0;
        foreach (Spectrum sp in spectra)
        {
            if (!fileIds.TryGetValue(sp.SourceFile, out long fid))
            {
                insFile.Parameters["$f"].Value = sp.SourceFile;
                fileIds[sp.SourceFile] = fid = (long)insFile.ExecuteScalar()!;
            }
            var (mz, it) = PeakSelection.Select(sp.Mz, sp.Intensity, s.MaxPeaks, sp.PrecursorMz, s, stats);
            double maxI = it.Length > 0 ? it.Max() : 1.0;
            var norm = it.Select(v => v / maxI * 10000.0).ToArray();
            double tic = 0; foreach (double v in it) tic += v;
            var (mb, ib) = PackPeaks(mz, norm, compress);

            insRef.Parameters["$mz"].Value = sp.PrecursorMz;
            insRef.Parameters["$z"].Value = sp.Charge;
            insRef.Parameters["$n"].Value = mz.Length;
            insRef.Parameters["$rt"].Value = sp.RetentionTime;
            insRef.Parameters["$tic"].Value = tic;
            insRef.Parameters["$name"].Value = FeatureName(namePrefix, sp);
            insRef.Parameters["$adduct"].Value = AdductDumpire(sp.Charge);
            insRef.Parameters["$fid"].Value = fid;
            insRef.Parameters["$sid"].Value = sp.ScanId.ToString(CultureInfo.InvariantCulture);
            long refId = (long)insRef.ExecuteScalar()!;
            insPeaks.Parameters["$id"].Value = refId; insPeaks.Parameters["$m"].Value = mb; insPeaks.Parameters["$i"].Value = ib;
            insPeaks.ExecuteNonQuery();
            insRt.Parameters["$id"].Value = refId; insRt.Parameters["$fid"].Value = fid; insRt.Parameters["$rt"].Value = sp.RetentionTime;
            insRt.ExecuteNonQuery();
            written++;
        }

        string lsid = $"urn:lsid:proteome.gs.washington.edu:spectral_library:bibliospec:redundant:{namePrefix}_dia_umpire_gpf";
        using (var info = Cmd(con, tx, "INSERT INTO LibInfo (libLSID, createTime, numSpecs, majorVersion, minorVersion) VALUES ($l,$t,$n,1,11)", "$l", "$t", "$n"))
        {
            info.Parameters["$l"].Value = lsid;
            info.Parameters["$t"].Value = DateTime.Now.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture);
            info.Parameters["$n"].Value = written;
            info.ExecuteNonQuery();
        }
        tx.Commit();
        return (written, stats);
    }

    internal static SqliteCommand Cmd(SqliteConnection con, SqliteTransaction? tx, string sql, params string[] parameters)
    {
        var c = con.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        foreach (string p in parameters) c.Parameters.Add(new SqliteParameter(p, null));
        return c;
    }
}
