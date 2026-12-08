using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Echo.App.Engine;

/// <summary>
/// Detached signature of the update manifest (<c>version.json.sig</c>, next to
/// <c>version.json</c> in the same release). The signature covers the EXACT bytes of
/// version.json, which carry the sha256 of the zip, so the package is covered too.
///
/// Algorithm: ECDSA over NIST P-256 with SHA-256, signature in the IEEE P1363 form (r || s,
/// 64 bytes). It is in the .NET base class library (no package), on .NET 8 and .NET 10;
/// Ed25519 is not. Public keys are X.509 SubjectPublicKeyInfo (DER), base64.
///
/// File format (UTF-8 text, at most <see cref="MaxSignatureBytes"/> bytes):
/// <code>
/// echo-update-signature-v1
/// &lt;key id&gt; &lt;base64 signature&gt;
/// [one more line per extra key, used while changing keys]
/// </code>
/// The key id (16 hex digits, <see cref="KeyId"/>) only picks which embedded key to try; it
/// proves nothing by itself.
///
/// This file has no dependency outside the base class library: the release signing tool
/// compiles the same file, so a signature is checked with the code the application runs.
/// </summary>
public static class UpdateSignature
{
    public const string Header = "echo-update-signature-v1";
    public const int MaxSignatureBytes = 4096;
    public const int MaxLines = 4;
    public const int SignatureBytes = 64;
    private const string P256Oid = "1.2.840.10045.3.1.7";

    // Reasons, written to the log as they are (no personal data, no address).
    public const string ReasonMissing = "signature absente";
    public const string ReasonUnreadable = "signature illisible";
    public const string ReasonInvalid = "signature invalide";
    public const string ReasonUnknownKey = "signature faite par une clé inconnue";
    public const string ReasonBadEmbeddedKey = "clé publique embarquée illisible";
    public const string ReasonNoKey = "aucune clé publique embarquée";

    public sealed record Result(bool Ok, string? Reason, string? KeyId);

    private static readonly Regex LineRx = new(
        @"^([0-9a-f]{16}) ([A-Za-z0-9+/]+={0,2})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Where the signature of <paramref name="versionJsonUrl"/> is published.</summary>
    public static string SignatureUrl(string versionJsonUrl) => versionJsonUrl + ".sig";

    /// <summary>Short id of a public key: first 8 bytes of the SHA-256 of its DER encoding, in
    /// lowercase hex. Not secret, only used to choose the key to check against.</summary>
    public static string KeyId(string publicKeyBase64)
    {
        byte[] der;
        try { der = Convert.FromBase64String(publicKeyBase64.Trim()); }
        catch (FormatException) { der = Encoding.UTF8.GetBytes(publicKeyBase64); }
        return Convert.ToHexString(SHA256.HashData(der).AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>Imports a base64 SubjectPublicKeyInfo, refusing anything but a P-256 key.</summary>
    public static bool TryImport(string publicKeyBase64, out ECDsa? key)
    {
        key = null;
        ECDsa? k = null;
        try
        {
            var der = Convert.FromBase64String((publicKeyBase64 ?? "").Trim());
            k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(der, out int read);
            if (read != der.Length) { k.Dispose(); return false; }
            var p = k.ExportParameters(false);
            if (k.KeySize != 256 || p.Curve.Oid?.Value != P256Oid) { k.Dispose(); return false; }
            key = k;
            return true;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            k?.Dispose();
            return false;
        }
    }

    /// <summary>One signature line for <paramref name="data"/> made with <paramref name="privateKey"/>
    /// (used by the signing tool and by the tests; the application never signs).</summary>
    public static string SignLine(ECDsa privateKey, byte[] data)
    {
        var pub = Convert.ToBase64String(privateKey.ExportSubjectPublicKeyInfo());
        var sig = privateKey.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return KeyId(pub) + " " + Convert.ToBase64String(sig);
    }

    /// <summary>The signature file for these lines (LF line ends, final LF).</summary>
    public static string Render(IEnumerable<string> lines)
        => Header + "\n" + string.Concat(lines.Select(l => l + "\n"));

    /// <summary>
    /// Checks <paramref name="signatureFile"/> against <paramref name="data"/> (the exact bytes
    /// of version.json) and the embedded <paramref name="publicKeys"/>. Accepted when at least
    /// one line made by an embedded key verifies. Everything else is refused, fail closed:
    /// no key embedded, a malformed embedded key, a missing, oversized, non UTF-8 or malformed
    /// signature file, lines made only by unknown keys, or a line by a known key that does
    /// not verify.
    /// </summary>
    public static Result Verify(ReadOnlySpan<byte> data, byte[]? signatureFile, IReadOnlyList<string> publicKeys)
    {
        if (publicKeys is null || publicKeys.Count == 0) return new(false, ReasonNoKey, null);

        var keys = new Dictionary<string, ECDsa>(StringComparer.Ordinal);
        try
        {
            foreach (var pub in publicKeys)
            {
                if (!TryImport(pub, out var k)) return new(false, ReasonBadEmbeddedKey, null);
                keys[KeyId(pub)] = k!;
            }

            if (signatureFile is null) return new(false, ReasonMissing, null);
            var lines = ReadLines(signatureFile);
            if (lines is null) return new(false, ReasonUnreadable, null);

            bool sawKnown = false;
            foreach (var (id, sig) in lines)
            {
                if (!keys.TryGetValue(id, out var k)) continue;
                sawKnown = true;
                bool ok;
                try { ok = k.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation); }
                catch (CryptographicException) { ok = false; }
                if (ok) return new(true, null, id);
            }
            return new(false, sawKnown ? ReasonInvalid : ReasonUnknownKey, null);
        }
        finally
        {
            foreach (var k in keys.Values) k.Dispose();
        }
    }

    /// <summary>The (key id, signature) pairs of a signature file, or null when the file is not
    /// exactly in the expected form.</summary>
    internal static List<(string Id, byte[] Sig)>? ReadLines(byte[] file)
    {
        if (file.Length == 0 || file.Length > MaxSignatureBytes) return null;
        string text;
        try { text = new UTF8Encoding(false, true).GetString(file); }
        catch (DecoderFallbackException) { return null; }
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var raw = text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
        while (raw.Count > 0 && raw[^1].Length == 0) raw.RemoveAt(raw.Count - 1);
        if (raw.Count < 2 || raw.Count > MaxLines + 1 || raw[0] != Header) return null;

        var result = new List<(string, byte[])>();
        foreach (var line in raw.Skip(1))
        {
            var m = LineRx.Match(line);
            if (!m.Success) return null;
            byte[] sig;
            try { sig = Convert.FromBase64String(m.Groups[2].Value); }
            catch (FormatException) { return null; }
            if (sig.Length != SignatureBytes) return null;
            result.Add((m.Groups[1].Value, sig));
        }
        return result;
    }
}
