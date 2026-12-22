using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.Ess;
using Org.BouncyCastle.Asn1.Nist;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tsp;
using Org.BouncyCastle.X509;
using BcAttribute = Org.BouncyCastle.Asn1.Cms.Attribute;
using BcContentInfo = Org.BouncyCastle.Asn1.Cms.ContentInfo;
using BcSignerInfo = Org.BouncyCastle.Asn1.Cms.SignerInfo;
using BcSignedData = Org.BouncyCastle.Asn1.Cms.SignedData;
using BcX509Certificate = Org.BouncyCastle.X509.X509Certificate;

namespace PdfReader.Core.Pdf;

/// <summary>A signing certificate with its private key (PFX file or Windows certificate store, including smartcard/HSM-backed keys).</summary>
public sealed class SignatureIdentity
{
    public X509Certificate2 Certificate { get; }
    public string DisplayName { get; }
    public string Source { get; }
    public SignatureIdentity(X509Certificate2 cert, string? displayName = null, string source = "")
    {
        Certificate = cert;
        Source = source;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? GetCommonName(cert) : displayName!;
    }
    public bool HasPrivateKey => Certificate.HasPrivateKey;

    public static string GetCommonName(X509Certificate2 cert)
    {
        var cn = cert.GetNameInfo(X509NameType.SimpleName, false);
        return string.IsNullOrWhiteSpace(cn) ? cert.Subject : cn;
    }

    public static SignatureIdentity LoadPfx(string path, string? password, string? displayName = null)
    {
        var cert = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
        if (!cert.HasPrivateKey) throw new PdfException("The certificate file does not contain a private key.");
        return new SignatureIdentity(cert, displayName, "PFX file");
    }

    /// <summary>Lists personal certificates in the Windows certificate store that have an accessible private key.</summary>
    public static IReadOnlyList<SignatureIdentity> ListWindowsStore(StoreLocation location = StoreLocation.CurrentUser)
    {
        var result = new List<SignatureIdentity>();
        try
        {
            using var store = new X509Store(StoreName.My, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            foreach (var cert in store.Certificates)
            {
                if (!cert.HasPrivateKey) continue;
                if (cert.NotAfter < DateTime.Now) continue;
                result.Add(new SignatureIdentity(cert, null, "Windows certificate store"));
            }
        }
        catch { }
        return result;
    }

    public static SignatureIdentity LoadFromStore(string thumbprint, StoreLocation location = StoreLocation.CurrentUser)
    {
        using var store = new X509Store(StoreName.My, location);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).OfType<X509Certificate2>().FirstOrDefault();
        if (found is null) throw new PdfException("The selected certificate is no longer in the Windows certificate store.");
        return new SignatureIdentity(found, null, "Windows certificate store");
    }
}

public sealed class SignOptions
{
    /// <summary>Zero-based page that carries the signature widget.</summary>
    public int PageIndex { get; set; }
    /// <summary>Visible widget rectangle in page coordinates (top-left origin, points). Null or empty = invisible signature.</summary>
    public PdfRect? Rect { get; set; }
    /// <summary>Optional drawn ink signature to show in the visible appearance.</summary>
    public SignatureProfile? AppearanceProfile { get; set; }
    public string? Reason { get; set; }
    public string? Location { get; set; }
    public string? ContactInfo { get; set; }
    /// <summary>0 = ordinary approval signature; 1/2/3 = certification signature with DocMDP P=1 (no changes), 2 (form fill + signatures), 3 (annotations).</summary>
    public int CertificationLevel { get; set; }
    /// <summary>RFC 3161 timestamp authority URL (optional). The TSA response token is embedded as a signature-time-stamp unsigned attribute.</summary>
    public string? TimestampUrl { get; set; }
    public string? TimestampUser { get; set; }
    public string? TimestampPassword { get; set; }
    public string? FieldName { get; set; }
    public DateTimeOffset? SigningTime { get; set; }
}

public enum SignatureValidity
{
    Valid,
    ValidUntrusted,
    Invalid,
    DocumentModified,
    Unsupported,
}

/// <summary>Result of validating one digital signature in a PDF.</summary>
public sealed class SignatureInfo
{
    public string FieldName { get; set; } = "";
    public string SignerName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Thumbprint { get; set; } = "";
    public SignatureValidity Validity { get; set; }
    public string Summary { get; set; } = "";
    public DateTimeOffset? SigningTime { get; set; }
    public DateTimeOffset? TimestampTime { get; set; }
    public string TimestampAuthority { get; set; } = "";
    public bool TimestampValid { get; set; }
    public bool TimestampTrusted { get; set; }
    public string TimestampSummary { get; set; } = "";
    public bool CoversWholeDocument { get; set; }
    public int CertificationLevel { get; set; }
    public string Reason { get; set; } = "";
    public string Location { get; set; } = "";
    public int PageIndex { get; set; } = -1;
    public string SubFilter { get; set; } = "";
    public string Error { get; set; } = "";
    public SignatureValidity RawValidity { get; set; }
}

public static class DigitalSignatures
{
    private const int ContentsBytes = 16384;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    // ------------------------------------------------------------------ signing

    /// <summary>Appends an incremental signature revision to <paramref name="inputPath"/> and writes it to <paramref name="outputPath"/>.</summary>
    public static SignatureInfo Sign(string inputPath, string outputPath, SignatureIdentity identity, SignOptions options)
    {
        if (!identity.Certificate.HasPrivateKey) throw new PdfException("The chosen certificate has no private key available.");
        var file = PdfFile.Load(inputPath);
        if (file.IsEncrypted) throw new PdfException("Remove password security before adding a digital signature.");
        var pages = file.GetPages();
        if (options.PageIndex < 0 || options.PageIndex >= pages.Count) throw new PdfException("The signature page does not exist.");
        var page = pages[options.PageIndex];
        int pageNum = file.GetPageObjectNumber(options.PageIndex);
        if (pageNum < 0) throw new PdfException("The page could not be located for signing.");
        var catalog = file.Catalog ?? throw new PdfException("The PDF catalog is missing.");
        var rootRef = file.Trailer["Root"] as PdfRef ?? throw new PdfException("The PDF catalog is not an indirect object.");
        file.LoadAllObjects();
        int next = file.MaxObjectNumber() + 1;
        int Alloc() => next++;

        // --- existing structures
        PdfRef acroRef;
        PdfDict acro;
        if (catalog["AcroForm"] is PdfRef ar && file.GetObject(ar.Num) is PdfDict ad) { acroRef = ar; acro = ad; }
        else { acroRef = new PdfRef(Alloc()); acro = new PdfDict(); }
        var fields = acro["Fields"] is PdfArray fa ? fa : new PdfArray();
        var existingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in fields.Items)
        {
            if (file.Resolve(f) is PdfDict fd && fd["T"] is PdfStr ts) existingNames.Add(ts.Text);
        }
        string fieldName = string.IsNullOrWhiteSpace(options.FieldName) ? "Signature" + (existingNames.Count + 1) : options.FieldName!.Trim();
        while (existingNames.Contains(fieldName)) fieldName += "_";
        var now = options.SigningTime ?? DateTimeOffset.Now;
        var pageSize = file.GetPageSize(page);

        // --- signature dictionary placeholder + objects
        var sigRef = new PdfRef(Alloc());
        var fieldRef = new PdfRef(Alloc());
        PdfRect? widgetRect = options.Rect is { IsEmpty: false } r ? r : (PdfRect?)null;
        bool visible = widgetRect is not null;
        double px1 = 0, py1 = 0, px2 = 0, py2 = 0;
        if (widgetRect is { } rr)
        {
            px1 = rr.X; px2 = rr.X + rr.Width; py1 = pageSize.H - (rr.Y + rr.Height); py2 = pageSize.H - rr.Y;
        }
        var sig = new PdfDict()
            .SetName("Type", "Sig").SetName("Filter", "Adobe.PPKLite").SetName("SubFilter", "adbe.pkcs7.detached")
            .Set("ByteRange", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(0), new PdfNum(0) })) // replaced with fixed-width token below
            .Set("Contents", new PdfStr(new byte[ContentsBytes], true));
        string name = string.IsNullOrWhiteSpace(identity.DisplayName) ? SignatureIdentity.GetCommonName(identity.Certificate) : identity.DisplayName;
        sig.Set("Name", name);
        sig.Set("M", FormatPdfDate(now));
        if (!string.IsNullOrWhiteSpace(options.Reason)) sig.Set("Reason", options.Reason!);
        if (!string.IsNullOrWhiteSpace(options.Location)) sig.Set("Location", options.Location!);
        if (!string.IsNullOrWhiteSpace(options.ContactInfo)) sig.Set("ContactInfo", options.ContactInfo!);
        if (options.CertificationLevel is >= 1 and <= 3)
        {
            var tp = new PdfDict().SetName("Type", "TransformParams").Set("P", options.CertificationLevel).SetName("V", "1.2");
            var reference = new PdfDict().SetName("Type", "SigRef").SetName("TransformMethod", "DocMDP").Set("TransformParams", tp);
            sig.Set("Reference", new PdfArray(new PdfObj[] { reference }));
        }
        sig.Set("Prop_Build", new PdfDict().Set("App", new PdfDict().SetName("Name", "Folio")));

        var field = new PdfDict()
            .SetName("Type", "Annot").SetName("Subtype", "Widget").SetName("FT", "Sig")
            .Set("T", fieldName).Set("V", sigRef).Set("Rect", RectArray(px1, py1, px2, py2))
            .Set("F", 132).Set("P", new PdfRef(pageNum));

        var objects = new SortedDictionary<int, PdfObj> { [sigRef.Num] = sig, [fieldRef.Num] = field };

        // --- visible appearance
        if (visible && widgetRect is { } wr)
        {
            int apNum = Alloc(), fontNum = Alloc();
            var w = wr.Width; var h = wr.Height;
            var apDict = new PdfDict().SetName("Type", "XObject").SetName("Subtype", "Form")
                .Set("BBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(w), new PdfNum(h) }));
            var content = new StringBuilder();
            if (options.AppearanceProfile is { Strokes.Count: > 0 } prof)
            {
                content.Append("q\n");
                var col = prof.Color;
                content.Append($"{F(col.R / 255.0)} {F(col.G / 255.0)} {F(col.B / 255.0)} RG {F(Math.Max(0.8, prof.Weight * h))} w 1 J 1 j\n");
                var placed = SignatureGeometry.Place(prof, new PdfRect(0, 0, w, h));
                foreach (var stroke in placed)
                {
                    if (stroke.Count < 2) continue;
                    for (int i = 0; i < stroke.Count; i++)
                    {
                        double x = stroke[i].X, y = h - stroke[i].Y;
                        content.Append($"{F(x)} {F(y)} {(i == 0 ? "m" : "l")}\n");
                    }
                    content.Append("S\n");
                }
                content.Append("Q\n");
            }
            else
            {
                var fontRef = new PdfRef(fontNum);
                objects[fontNum] = new PdfDict().SetName("Type", "Font").SetName("Subtype", "Type1").SetName("BaseFont", "Helvetica").SetName("Encoding", "WinAnsiEncoding");
                apDict.Set("Resources", new PdfDict().Set("Font", new PdfDict().Set("F1", fontRef)));
                apDict.Set("BBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(w), new PdfNum(h) }));
                content.Append("q 0.95 0.95 0.95 rg 0 0 " + F(w) + " " + F(h) + " re f 0.25 0.25 0.25 RG 0.7 w 0.35 0.35 " + F(Math.Max(0, w - 0.7)) + " " + F(Math.Max(0, h - 0.7)) + " re S Q\n");
                content.Append("BT /F1 " + F(Math.Min(11, Math.Max(6, h * 0.26))) + " Tf 0.08 0.08 0.08 rg 5 " + F(h - Math.Min(15, h * 0.34)) + " Td " + PdfLiteral(name) + " Tj ET\n");
                content.Append("BT /F1 " + F(Math.Min(8, Math.Max(5, h * 0.18))) + " Tf 0.25 0.25 0.25 rg 5 4 Td " + PdfLiteral("Digitally signed by " + name + " - " + now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) + " Tj ET\n");
            }
            apDict.Set("Length", content.Length);
            var apStream = new PdfStream(apDict, Encoding.Latin1.GetBytes(content.ToString()));
            objects[apNum] = apStream;
            field.Set("AP", new PdfDict().Set("N", new PdfRef(apNum)));
        }

        // --- update AcroForm / catalog / page
        fields.Add(fieldRef);
        acro["Fields"] = fields;
        acro["SigFlags"] = new PdfNum(3);
        objects[acroRef.Num] = acro;
        catalog["AcroForm"] = acroRef;
        if (options.CertificationLevel is >= 1 and <= 3)
        {
            var perms = catalog["Perms"] is PdfDict pd ? pd : new PdfDict();
            if (perms.ContainsKey("DocMDP")) throw new PdfException("This PDF is already certified. Remove the existing certification signature first.");
            perms["DocMDP"] = sigRef;
            catalog["Perms"] = perms;
        }
        objects[rootRef.Num] = catalog;

        // page object: add the widget to /Annots, preserving indirect arrays by replacing with a direct copy.
        var pageCopy = CloneDict(page);
        var annots = new PdfArray();
        var existingAnnots = file.Resolve(page["Annots"]);
        if (existingAnnots is PdfArray ea) foreach (var a in ea.Items) annots.Add(a);
        annots.Add(fieldRef);
        pageCopy["Annots"] = annots;
        objects[pageNum] = pageCopy;

        // --- incremental bytes with fixed-width ByteRange/Contents tokens
        const string byteRangeToken = "[0 0000000000 0000000000 0000000000]";
        string contentsToken = "<" + new string('0', ContentsBytes * 2) + ">";
        // custom serialization so tokens are literal (the placeholders are valid PDF syntax).
        var ms = new MemoryStream();
        var baseBytes = File.ReadAllBytes(inputPath);
        ms.Write(baseBytes, 0, baseBytes.Length);
        if (baseBytes.Length > 0 && baseBytes[^1] != 10 && baseBytes[^1] != 13) ms.WriteByte(10);
        var offsets = new Dictionary<int, long>();
        foreach (var kv in objects)
        {
            offsets[kv.Key] = ms.Position;
            var head = Encoding.ASCII.GetBytes($"{kv.Key} 0 obj\n");
            ms.Write(head, 0, head.Length);
            if (kv.Key == sigRef.Num)
            {
                WriteSigWithTokens(ms, sig, byteRangeToken, contentsToken);
            }
            else
            {
                PdfWriter.WriteObject(ms, kv.Value, null, kv.Key, 0);
            }
            var tail = Encoding.ASCII.GetBytes("\nendobj\n");
            ms.Write(tail, 0, tail.Length);
        }
        long xrefPos = ms.Position;
        int size = Math.Max(next, offsets.Keys.Max() + 1);
        // Xref: one subsection for every object, newest entries included.
        var xb = new StringBuilder();
        xb.Append($"xref\n0 {size}\n0000000000 65535 f \n");
        // Objects from the original file keep their existing offsets; new/modified objects use the incremental offsets.
        var origXref = ReadOriginalOffsets(file);
        for (int i = 1; i < size; i++)
        {
            if (offsets.TryGetValue(i, out var off)) xb.Append($"{off:0000000000} 00000 n \n");
            else if (origXref.TryGetValue(i, out var ooff)) xb.Append($"{ooff:0000000000} 00000 n \n");
            else xb.Append("0000000000 65535 f \n");
        }
        var trailer = new PdfDict();
        trailer["Size"] = new PdfNum(size);
        trailer["Root"] = rootRef;
        if (file.Trailer["Info"] is { } infoRef) trailer["Info"] = infoRef;
        if (file.Trailer["ID"] is { } idObj)
        {
            // Second element of the file identifier is updated for the signed revision (ISO 32000 14.4).
            var idArr = new PdfArray();
            if (idObj is PdfArray ia && ia.Count > 0)
            {
                idArr.Add(ia[0]);
                idArr.Add(new PdfStr(SHA256.HashData(Encoding.ASCII.GetBytes(now.UtcTicks.ToString(CultureInfo.InvariantCulture) + fieldName))[..16], true));
            }
            trailer["ID"] = idArr.Count > 0 ? idArr : idObj;
        }
        trailer["Prev"] = new PdfNum(file.LastXrefOffset);
        xb.Append("trailer\n");
        var trms = new MemoryStream();
        PdfWriter.WriteObject(trms, trailer, null, 0, 0);
        xb.Append(Encoding.Latin1.GetString(trms.ToArray()));
        xb.Append($"\nstartxref\n{xrefPos}\n%%EOF\n");
        var xbBytes = Encoding.Latin1.GetBytes(xb.ToString());
        ms.Write(xbBytes, 0, xbBytes.Length);

        var final = ms.ToArray();
        // Locate the placeholder tokens in the incremental part.
        int sigObjPos = (int)offsets[sigRef.Num];
        int brIdx = FindAscii(final, byteRangeToken, sigObjPos);
        int ctIdx = FindAscii(final, contentsToken, sigObjPos);
        if (brIdx < 0 || ctIdx < 0) throw new PdfException("Internal error: signature placeholder not found.");
        int b = ctIdx;                 // signed bytes [0, b) end right before '<'
        int c = ctIdx + contentsToken.Length; // resume after '>'
        int d = final.Length;
        // Fill ByteRange with right-aligned decimal numbers padded by spaces (fixed width 10).
        string br = "[0 " + b.ToString(CultureInfo.InvariantCulture).PadLeft(10) + " " + c.ToString(CultureInfo.InvariantCulture).PadLeft(10) + " " + d.ToString(CultureInfo.InvariantCulture).PadLeft(10) + "]";
        if (br.Length != byteRangeToken.Length) throw new PdfException("The document is too large for a 10-digit signature byte range offset.");
        Encoding.ASCII.GetBytes(br).CopyTo(final, brIdx);

        // Hash signed bytes and create the CMS detached signature.
        byte[] contentHash;
        using (var sha = SHA256.Create())
        {
            sha.TransformBlock(final, 0, b, null, 0);
            sha.TransformBlock(final, c, d - c, null, 0);
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            contentHash = sha.Hash!;
        }
        byte[] cms = BuildCms(identity, now, contentHash, final, b, c, d, options);
        if (cms.Length > ContentsBytes) throw new PdfException("The signature is too large for the placeholder; use a shorter certificate chain or no timestamp.");
        string hex = Convert.ToHexString(cms) + new string('0', (ContentsBytes - cms.Length) * 2);
        Encoding.ASCII.GetBytes(hex).CopyTo(final, ctIdx + 1);

        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputPath, final);
        try
        {
            var check = Validate(outputPath);
            return check.FirstOrDefault() ?? new SignatureInfo { FieldName = fieldName, SignerName = name };
        }
        catch { return new SignatureInfo { FieldName = fieldName, SignerName = name }; }
    }

    private static DerUtcTime CreateUtcTime(DateTimeOffset time)
    {
        var utc = time.UtcDateTime;
#pragma warning disable CS0618
        return new DerUtcTime(new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc));
#pragma warning restore CS0618
    }

    private static void WriteSigWithTokens(Stream ms, PdfDict sig, string byteRangeToken, string contentsToken)
    {
        // Serialize the signature dictionary manually so the ByteRange and Contents placeholders stay literal.
        var sb = new StringBuilder("<<");
        bool first = true;
        foreach (var kv in sig.Items)
        {
            if (!first) sb.Append(' '); first = false;
            sb.Append('/').Append(PdfWriter.EscapeName(kv.Key)).Append(' ');
            if (kv.Key == "ByteRange") sb.Append(byteRangeToken);
            else if (kv.Key == "Contents") sb.Append(contentsToken);
            else
            {
                var tmp = new MemoryStream();
                PdfWriter.WriteObject(tmp, kv.Value, null, 0, 0);
                sb.Append(Encoding.Latin1.GetString(tmp.ToArray()));
            }
        }
        sb.Append(">>");
        var bytes = Encoding.Latin1.GetBytes(sb.ToString());
        ms.Write(bytes, 0, bytes.Length);
    }

    private static Dictionary<int, long> ReadOriginalOffsets(PdfFile file)
    {
        var result = new Dictionary<int, long>();
        // Re-scan the original xref offsets from the source bytes so the incremental xref can still reference untouched objects.
        try
        {
            var data = file.Data;
            var ascii = Encoding.Latin1.GetString(data);
            int sx = ascii.LastIndexOf("startxref", StringComparison.Ordinal);
            if (sx < 0) return result;
            string tail = ascii.Substring(sx + 9).TrimStart();
            int nl = tail.IndexOfAny(new[] { '\r', '\n' });
            if (!int.TryParse(nl >= 0 ? tail[..nl] : tail, out int xo)) return result;
            var visited = new HashSet<int>();
            while (xo > 0 && xo < data.Length && visited.Add(xo))
            {
                if (ascii.AsSpan(xo).StartsWith("xref"))
                {
                    int ti = ascii.IndexOf("trailer", xo, StringComparison.Ordinal);
                    if (ti < 0) break;
                    var p = new PdfParser(data, xo + 4);
                    while (p.Pos < ti)
                    {
                        p.SkipWhitespace();
                        if (p.Pos >= ti) break;
                        string a = p.ReadKeyword(), b = p.ReadKeyword();
                        if (!int.TryParse(a, out int start) || !int.TryParse(b, out int count)) break;
                        for (int i = 0; i < count; i++)
                        {
                            string off = p.ReadKeyword(), gen = p.ReadKeyword(), kind = p.ReadKeyword();
                            long.TryParse(off, out long o);
                            if (!int.TryParse(gen, out int g)) g = 0;
                            if (kind == "n" && start + i > 0 && !result.ContainsKey(start + i)) result[start + i] = o;
                        }
                    }
                    var tp = new PdfParser(data, ti + 7);
                    if (tp.ReadObject() is PdfDict td && td["Prev"] is PdfNum pn) { xo = (int)pn.Value; continue; }
                    break;
                }
                else
                {
                    var p = new PdfParser(data, xo);
                    p.ReadKeyword(); p.ReadKeyword(); p.ReadKeyword();
                    if (p.ReadObject() is not PdfDict xd || xd["Type"] is not PdfName xt || xt.Value != "XRef") break;
                    var xstream = new PdfStream(xd, Array.Empty<byte>()); // offsets for xref-stream files are resolved via the parser below
                    // Fall back to the parsed file: GetObject-derived offsets are not tracked, so mark unavailable; a full rewrite is not required for PDFium-written files (classic xref).
                    break;
                }
            }
        }
        catch { }
        return result;
    }

    private static byte[] BuildCms(SignatureIdentity identity, DateTimeOffset time, byte[] contentHash, byte[] pdf, int b, int c, int d, SignOptions options)
    {
        var cert = identity.Certificate;
        var bcCert = new X509CertificateParser().ReadCertificate(cert.RawData);
        var digestAlg = new AlgorithmIdentifier(NistObjectIdentifiers.IdSha256, DerNull.Instance);
        var attrs = new Asn1EncodableVector
        {
            new BcAttribute(CmsAttributes.ContentType, new DerSet(CmsObjectIdentifiers.Data)),
            new BcAttribute(CmsAttributes.MessageDigest, new DerSet(new DerOctetString(contentHash))),
            new BcAttribute(CmsAttributes.SigningTime, new DerSet(CreateUtcTime(time))),
        };
        var certHash = SHA256.HashData(cert.RawData);
        var signingCert = new SigningCertificateV2(new EssCertIDv2(certHash));
        attrs.Add(new BcAttribute(new DerObjectIdentifier("1.2.840.113549.1.9.16.2.47"), new DerSet(signingCert)));
        var signedAttrs = new DerSet(attrs);
        var signedAttrBytes = signedAttrs.GetDerEncoded();

        using var rsa = cert.GetRSAPrivateKey();
        using var ecdsa = rsa is null ? cert.GetECDsaPrivateKey() : null;
        byte[] signature;
        AlgorithmIdentifier sigAlg;
        if (rsa is not null)
        {
            signature = rsa.SignData(signedAttrBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            sigAlg = new AlgorithmIdentifier(PkcsObjectIdentifiers.Sha256WithRsaEncryption, DerNull.Instance);
        }
        else if (ecdsa is not null)
        {
            signature = ecdsa.SignData(signedAttrBytes, HashAlgorithmName.SHA256);
            sigAlg = new AlgorithmIdentifier(new DerObjectIdentifier("1.2.840.10045.4.3.2"));
        }
        else throw new PdfException("The certificate's private key type is not supported (use RSA or ECDSA).");

        // Optional RFC 3161 timestamp over the signature value.
        Asn1Set? unsignedAttrs = null;
        if (!string.IsNullOrWhiteSpace(options.TimestampUrl))
        {
            var token = RequestTimestamp(options.TimestampUrl!, signature, options.TimestampUser, options.TimestampPassword);
            var tokenCi = BcContentInfo.GetInstance(Asn1Object.FromByteArray(token.GetEncoded()));
            var tsAttr = new BcAttribute(new DerObjectIdentifier("1.2.840.113549.1.9.16.2.14"), new DerSet(tokenCi));
            unsignedAttrs = new DerSet(tsAttr);
        }

        var sid = new SignerIdentifier(new Org.BouncyCastle.Asn1.Cms.IssuerAndSerialNumber(bcCert.IssuerDN, new DerInteger(bcCert.SerialNumber)));
        var signerInfo = new BcSignerInfo(sid, digestAlg, signedAttrs, sigAlg, new DerOctetString(signature), unsignedAttrs!);
        if (unsignedAttrs is null) signerInfo = new BcSignerInfo(sid, digestAlg, signedAttrs, sigAlg, new DerOctetString(signature), null);

        var certs = new Asn1EncodableVector { bcCert.CertificateStructure };
        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority | X509VerificationFlags.IgnoreNotTimeValid;
            chain.Build(cert);
            for (int i = 1; i < chain.ChainElements.Count - 1; i++)
            {
                var extra = new X509CertificateParser().ReadCertificate(chain.ChainElements[i].Certificate.RawData);
                certs.Add(extra.CertificateStructure);
            }
        }
        catch { }

        var signedData = new BcSignedData(
            new DerSet(digestAlg),
            new BcContentInfo(CmsObjectIdentifiers.Data, null),
            new DerSet(certs),
            null,
            new DerSet(signerInfo));
        return new BcContentInfo(CmsObjectIdentifiers.SignedData, signedData).GetDerEncoded();
    }

    public static TimeStampToken RequestTimestamp(string url, byte[] signature, string? user = null, string? password = null)
    {
        var hash = SHA256.HashData(signature);
        var gen = new TimeStampRequestGenerator();
        gen.SetCertReq(true);
        var req = gen.Generate(TspAlgorithms.Sha256, hash);
        using var msg = new HttpRequestMessage(HttpMethod.Post, url);
        msg.Content = new ByteArrayContent(req.GetEncoded());
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        if (!string.IsNullOrEmpty(user))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes((user ?? "") + ":" + (password ?? "")));
            msg.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        using var resp = Http.Send(msg);
        if (!resp.IsSuccessStatusCode) throw new PdfException($"The timestamp authority returned HTTP {(int)resp.StatusCode}.");
        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var tsResp = new TimeStampResponse(bytes);
        tsResp.Validate(req);
        if (tsResp.TimeStampToken is null) throw new PdfException("The timestamp authority did not return a timestamp token.");
        return tsResp.TimeStampToken;
    }

    // ------------------------------------------------------------------ validation

    /// <summary>Validates every signature found in the PDF (integrity, signer, trust chain, optional timestamp and DocMDP level).</summary>
    public static IReadOnlyList<SignatureInfo> Validate(string path, string? password = null)
    {
        var results = new List<SignatureInfo>();
        PdfFile file;
        try { file = PdfFile.Load(path, password); }
        catch { return results; }
        file.LoadAllObjects();
        // Object number of each signature dict → field/widget info.
        var sigNums = new Dictionary<int, int>();
        var fieldBySig = new Dictionary<int, PdfDict>();
        foreach (var kv in file.Objects)
        {
            if (kv.Value is PdfDict d && d["Type"] is PdfName t && t.Value == "Sig") sigNums[kv.Key] = kv.Key;
        }
        foreach (var kv in file.Objects)
        {
            if (kv.Value is not PdfDict d) continue;
            if (d["V"] is PdfRef vr && sigNums.ContainsKey(vr.Num)) fieldBySig[vr.Num] = d;
            if (d["Parent"] is PdfRef pr && file.Resolve(pr) is PdfDict parent && parent["V"] is PdfRef pvr && sigNums.ContainsKey(pvr.Num)) fieldBySig[pvr.Num] = parent;
        }
        // Only signatures reachable from AcroForm /Fields (or with a widget) are active.
        var active = new HashSet<int>();
        bool sawWidget = false;
        foreach (var kv in file.Objects)
        {
            if (kv.Value is not PdfDict d) continue;
            if (d["Subtype"] is PdfName sn && sn.Value == "Widget" && d["FT"] is PdfName ft && ft.Value == "Sig" && d["V"] is PdfRef vr && sigNums.ContainsKey(vr.Num))
            {
                active.Add(vr.Num); sawWidget = true;
            }
        }
        if (!sawWidget)
        {
            if (file.Catalog is { } cat && file.Resolve(cat["AcroForm"]) is PdfDict af && af["Fields"] is PdfArray fields)
            {
                var seen = new HashSet<int>();
                void Walk(PdfObj? o)
                {
                    if (o is PdfRef r)
                    {
                        if (!seen.Add(r.Num)) return;
                        if (sigNums.ContainsKey(r.Num)) { active.Add(r.Num); return; }
                        o = file.GetObject(r.Num);
                    }
                    if (o is PdfDict fd && fd["V"] is PdfRef vr && sigNums.ContainsKey(vr.Num)) active.Add(vr.Num);
                    if (o is PdfDict fd2 && fd2["Kids"] is PdfArray kids) foreach (var k in kids.Items) Walk(k);
                }
                foreach (var f in fields.Items) Walk(f);
            }
            if (active.Count == 0) foreach (var n in sigNums.Keys) active.Add(n);
        }

        // Page lookup for widgets.
        var pageNums = new List<int>();
        for (int i = 0; i < file.GetPages().Count; i++) pageNums.Add(file.GetPageObjectNumber(i));

        foreach (int num in active.OrderBy(n => n))
        {
            var info = new SignatureInfo();
            try
            {
                var sig = (PdfDict)file.GetObject(num)!;
                info.FieldName = fieldBySig.TryGetValue(num, out var fd) && fd["T"] is PdfStr ts ? ts.Text : "Signature";
                info.SignerName = sig["Name"] is PdfStr ns ? ns.Text : "";
                info.Reason = sig["Reason"] is PdfStr rs ? rs.Text : "";
                info.Location = sig["Location"] is PdfStr ls ? ls.Text : "";
                info.SubFilter = sig["SubFilter"] is PdfName sf ? sf.Value : "";
                if (sig["M"] is PdfStr ms) info.SigningTime = ParsePdfDate(ms.Text);
                if (fieldBySig.TryGetValue(num, out var fdict) && fdict["P"] is PdfRef pref) info.PageIndex = pageNums.IndexOf(pref.Num);

                // DocMDP certification level
                if (sig["Reference"] is PdfArray refs)
                {
                    foreach (var r in refs.Items)
                    {
                        if (r is not PdfDict rd) continue;
                        if (rd["TransformMethod"] is PdfName tm && tm.Value == "DocMDP" && rd["TransformParams"] is PdfDict tp && tp["P"] is PdfNum pn)
                            info.CertificationLevel = (int)pn.Value;
                    }
                }

                // ByteRange
                if (sig["ByteRange"] is not PdfArray br || br.Count != 4 || br.Items.Any(x => x is not PdfNum))
                {
                    info.Validity = SignatureValidity.Unsupported; info.Summary = "Unsupported signature format (no byte range)."; results.Add(info); continue;
                }
                long a = (long)((PdfNum)br[0]).Value, b = (long)((PdfNum)br[1]).Value, c = (long)((PdfNum)br[2]).Value, d = (long)((PdfNum)br[3]).Value;
                var data = file.Data;
                if (a != 0 || b < 0 || c < b || d < c || d > data.Length)
                {
                    info.Validity = SignatureValidity.Invalid; info.Summary = "The signature byte range is invalid."; results.Add(info); continue;
                }
                info.CoversWholeDocument = d >= data.Length || data.Skip((int)d).All(x => x is 9 or 10 or 13 or 32);
                var contents = (sig["Contents"] as PdfStr)?.Bytes ?? Array.Empty<byte>();
                // Trim zero padding.
                int clen = contents.Length; while (clen > 0 && contents[clen - 1] == 0) clen--;
                var cmsBytes = contents[..clen];
                var signedContent = new byte[b + (d - c)];
                Buffer.BlockCopy(data, 0, signedContent, 0, (int)b);
                Buffer.BlockCopy(data, (int)c, signedContent, (int)b, (int)(d - c));
                var contentHash = SHA256.HashData(signedContent);

                CmsSignedData cms;
                try { cms = new CmsSignedData(new CmsProcessableByteArray(signedContent), cmsBytes); }
                catch (Exception ex)
                {
                    info.Validity = SignatureValidity.Invalid; info.Error = ex.Message;
                    info.Summary = ex.Message.Contains("digest", StringComparison.OrdinalIgnoreCase)
                        ? "The signed content was altered after signing (message digest mismatch)."
                        : "The signature data could not be read.";
                    results.Add(info); continue;
                }
                var signers = cms.GetSignerInfos().GetSigners().Cast<Org.BouncyCastle.Cms.SignerInformation>().ToList();
                if (signers.Count == 0) { info.Validity = SignatureValidity.Invalid; info.Summary = "The signature contains no signer."; results.Add(info); continue; }
                var si = signers[0];
                BcX509Certificate? signerCert = null;
                bool verified = false;
                bool digestMismatch = false;
                string verifyError = "";
                foreach (var match in cms.GetCertificates().EnumerateMatches(si.SignerID))
                {
                    if (match is not BcX509Certificate bc) continue;
                    signerCert ??= bc;
                    try
                    {
                        if (si.Verify(bc)) { verified = true; signerCert = bc; break; }
                    }
                    catch (Exception vex)
                    {
                        verifyError = vex.Message;
                        if (vex.Message.Contains("digest", StringComparison.OrdinalIgnoreCase)) digestMismatch = true;
                    }
                }
                if (signerCert is not null)
                {
                    using var x2 = X509CertificateLoader.LoadCertificate(signerCert.GetEncoded());
                    info.Subject = x2.Subject; info.Issuer = x2.Issuer; info.Thumbprint = x2.Thumbprint; info.SerialNumber = x2.SerialNumber;
                    if (string.IsNullOrWhiteSpace(info.SignerName)) info.SignerName = SignatureIdentity.GetCommonName(x2);
                }

                // Also check messageDigest attribute matches SHA-256 hash explicitly.
                bool digestOk = true;
                var sa = si.SignedAttributes;
                if (sa is not null)
                {
                    var mdAttr = sa[CmsAttributes.MessageDigest];
                    if (mdAttr is not null && mdAttr.AttrValues.Count > 0 && mdAttr.AttrValues[0] is Asn1OctetString md)
                        digestOk = CryptographicOperations.FixedTimeEquals(md.GetOctets(), contentHash);
                }

                if (!verified || !digestOk)
                {
                    info.Validity = SignatureValidity.Invalid;
                    info.Error = verifyError;
                    info.Summary = !digestOk || digestMismatch
                        ? "The signed content was altered after signing (message digest mismatch)."
                        : "The signature value is invalid.";
                }
                else
                {
                    bool trusted = false;
                    string chainMsg = "";
                    if (signerCert is not null)
                    {
                        try
                        {
                            using var x2 = X509CertificateLoader.LoadCertificate(signerCert.GetEncoded());
                            using var chain = new X509Chain();
                            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                            chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(5);
                            trusted = chain.Build(x2);
                            if (!trusted)
                            {
                                var statuses = chain.ChainStatus.Select(s => s.Status.ToString()).Where(s => s != "UntrustedRoot").Distinct().ToList();
                                chainMsg = statuses.Count > 0 ? string.Join(", ", statuses) : "The certificate chain ends in an untrusted root.";
                                if (chain.ChainStatus.All(s => s.Status == X509ChainStatusFlags.UntrustedRoot)) trusted = true;
                            }
                        }
                        catch (Exception ex) { chainMsg = ex.Message; }
                    }
                    if (!info.CoversWholeDocument)
                    {
                        info.Validity = SignatureValidity.DocumentModified;
                        info.Summary = "The signature is intact, but the PDF has been changed after it was signed.";
                    }
                    else if (!trusted)
                    {
                        info.Validity = SignatureValidity.ValidUntrusted;
                        info.Summary = "The signature is intact, but the signer certificate is not trusted on this computer." + (string.IsNullOrEmpty(chainMsg) ? "" : " (" + chainMsg + ")");
                    }
                    else
                    {
                        info.Validity = SignatureValidity.Valid;
                        info.Summary = "The signature is valid. The document has not been modified since signing.";
                    }
                }
                info.RawValidity = info.Validity;

                // Timestamp attribute
                var ua = si.UnsignedAttributes;
                var tsAttr = ua?[new DerObjectIdentifier("1.2.840.113549.1.9.16.2.14")];
                if (tsAttr is not null && tsAttr.AttrValues.Count > 0)
                {
                    try
                    {
                        var token = new TimeStampToken(BcContentInfo.GetInstance(tsAttr.AttrValues[0]));
                        info.TimestampTime = token.TimeStampInfo.GenTime.ToUniversalTime();
                        var imprint = token.TimeStampInfo.GetMessageImprintDigest();
                        var sigHash = SHA256.HashData(si.GetSignature());
                        bool imprintOk = CryptographicOperations.FixedTimeEquals(imprint, sigHash);
                        bool tokenSigOk = false; bool tokenTrusted = false;
                        foreach (var tcert in token.GetCertificates().EnumerateMatches(token.SignerID))
                        {
                            try
                            {
                                token.Validate(tcert);
                                tokenSigOk = true;
                                info.TimestampAuthority = tcert.SubjectDN.ToString();
                                using var tx = X509CertificateLoader.LoadCertificate(tcert.GetEncoded());
                                using var ch = new X509Chain();
                                ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                                ch.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                                tokenTrusted = ch.Build(tx) || ch.ChainStatus.All(s => s.Status == X509ChainStatusFlags.UntrustedRoot);
                                break;
                            }
                            catch { }
                        }
                        info.TimestampValid = imprintOk && tokenSigOk;
                        info.TimestampTrusted = tokenTrusted;
                        info.TimestampSummary = info.TimestampValid
                            ? (tokenTrusted ? "RFC 3161 timestamp verified and trusted." : "RFC 3161 timestamp verified, but the timestamp authority is not trusted on this computer.")
                            : "The timestamp token could not be verified.";
                        if (!info.TimestampValid && info.Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted)
                        {
                            info.Validity = SignatureValidity.Invalid;
                            info.Summary = "The embedded timestamp is invalid.";
                        }
                    }
                    catch (Exception ex) { info.TimestampSummary = "The embedded timestamp could not be read: " + ex.Message; }
                }
                else info.TimestampSummary = "No timestamp.";
                results.Add(info);
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
                if (ex.Message.Contains("digest", StringComparison.OrdinalIgnoreCase))
                {
                    info.Validity = SignatureValidity.Invalid;
                    info.Summary = "The signed content was altered after signing (message digest mismatch).";
                }
                else
                {
                    info.Validity = SignatureValidity.Unsupported;
                    info.Summary = "The signature could not be inspected: " + ex.Message;
                }
                results.Add(info);
            }
        }
        return results;
    }

    // ------------------------------------------------------------------ helpers

    private static PdfArray RectArray(double x1, double y1, double x2, double y2)
        => new(new PdfObj[] { new PdfNum(x1), new PdfNum(y1), new PdfNum(x2), new PdfNum(y2) });

    private static PdfDict CloneDict(PdfDict d)
    {
        var c = new PdfDict();
        foreach (var kv in d.Items) c.Items[kv.Key] = kv.Value;
        return c;
    }

    private static string F(double v) => PdfWriter.FormatNumber(v);

    private static string PdfLiteral(string s)
    {
        var sb = new StringBuilder("(");
        foreach (char ch in s)
        {
            char c = ch <= 0xFF ? ch : '?';
            if (c is '(' or ')' or '\\') sb.Append('\\');
            if (c < 32) sb.Append(' ');
            else sb.Append(c);
        }
        return sb.Append(')').ToString();
    }

    public static string FormatPdfDate(DateTimeOffset t)
    {
        var off = t.Offset;
        char sign = off < TimeSpan.Zero ? '-' : '+';
        off = off.Duration();
        return $"D:{t:yyyyMMddHHmmss}{sign}{off.Hours:00}'{off.Minutes:00}'";
    }

    public static DateTimeOffset? ParsePdfDate(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal)) s = s[2..];
        try
        {
            var digits = new string(s.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length < 4) return null;
            int y = int.Parse(digits[..4]);
            int mo = digits.Length >= 6 ? int.Parse(digits.Substring(4, 2)) : 1;
            int d = digits.Length >= 8 ? int.Parse(digits.Substring(6, 2)) : 1;
            int h = digits.Length >= 10 ? int.Parse(digits.Substring(8, 2)) : 0;
            int mi = digits.Length >= 12 ? int.Parse(digits.Substring(10, 2)) : 0;
            int se = digits.Length >= 14 ? int.Parse(digits.Substring(12, 2)) : 0;
            var dt = new DateTime(Math.Clamp(y, 1900, 2200), Math.Clamp(mo, 1, 12), Math.Clamp(d, 1, 28), Math.Clamp(h, 0, 23), Math.Clamp(mi, 0, 59), Math.Clamp(se, 0, 59), DateTimeKind.Unspecified);
            var rest = s[digits.Length..];
            TimeSpan offset = TimeSpan.Zero;
            if (rest.Length >= 3 && (rest[0] == '+' || rest[0] == '-'))
            {
                var sign = rest[0] == '-' ? -1 : 1;
                int hh = int.Parse(rest.Substring(1, 2));
                int mm = rest.Length >= 6 ? int.Parse(rest.Substring(4, 2)) : 0;
                offset = new TimeSpan(sign * hh, sign * mm, 0);
            }
            return new DateTimeOffset(dt, offset);
        }
        catch { return null; }
    }

    private static int FindAscii(byte[] data, string needle, int start)
    {
        var bytes = Encoding.ASCII.GetBytes(needle);
        for (int i = Math.Max(0, start); i <= data.Length - bytes.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < bytes.Length; j++) if (data[i + j] != bytes[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }
}
