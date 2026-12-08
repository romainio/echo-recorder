using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Echo.Core;
using Echo.Core.Models;

namespace Echo.App.Engine;

/// <summary>
/// Admin-free update via the <c>version.json</c> of the latest GitHub release (no other
/// source is accepted, see <see cref="RefusedSource"/>): numeric-tuple version compare,
/// sha256 (mandatory) + zip-CRC integrity, staging in a random <c>%TEMP%\echo_update_*</c> folder, a one-deep <c>.previous</c> backup, and a detached
/// applier/rollback that runs AFTER the app closes (so locked runtime files copy) then
/// relaunches. The applier is a small <c>.cmd</c> (run by cmd.exe, not the locked
/// Echo.exe) that backs up, robocopies with retry-on-lock, and relaunches Echo.exe.
/// </summary>
public static class Updater
{
    private const string BackupDir = ".previous";
    // Top-level dirs never backed up/restored (heavy or off-code); + "*.log".
    private static readonly string[] SkipTop = { BackupDir, "recordings", "dist", "build" };

    // ── version.json check ───────────────────────────────────────────────────────

    /// <summary>Returns an <see cref="UpdateInfo"/> or null (no URL / error). Comparison is
    /// numeric-tuple so <c>4.10 &gt; 4.9</c>. An update that could not be installed safely (no
    /// sha256, or a plain-http source) is reported as NOT available, with the reason logged:
    /// advertising it would only end in a refused download.</summary>
    public static UpdateInfo? Check(string updateUrl, string currentVersion)
        => Check(updateUrl, currentVersion, url => ReadRemoteBytes(url, TimeSpan.FromSeconds(10)), EchoConstants.UpdatePublicKeys);

    /// <summary>Why the last check refused an update on its signature (one of the
    /// <see cref="UpdateSignature"/> reasons), or null when the last check did not. Lets the
    /// caller tell the user that an update was refused instead of "up to date".</summary>
    public static string? LastSignatureRefusal { get; private set; }

    private static int _unsignedLogged;

    /// <summary>Lets a test see the "no key embedded" line again (it is written once per run).</summary>
    internal static void ResetUnsignedNotice() => Interlocked.Exchange(ref _unsignedLogged, 0);

    /// <summary>
    /// The check with its fetch and its keys passed in (tests). <paramref name="fetch"/> returns
    /// the bytes at an address, null when it does not exist (HTTP 404), and throws on any other
    /// failure. When at least one public key is embedded, version.json.sig is fetched and
    /// checked against the EXACT bytes of version.json before any field is read;
    /// any problem refuses the update. With no key embedded, the sha256 alone protects the
    /// package, and the log says so once per run.
    /// </summary>
    internal static UpdateInfo? Check(string updateUrl, string currentVersion, Func<string, byte[]?> fetch, IReadOnlyList<string> publicKeys)
    {
        LastSignatureRefusal = null;   // only this check's verdict counts
        if (string.IsNullOrWhiteSpace(updateUrl)) return null;
        if (RefusedSource(updateUrl) is { } why0) { Log.Info($"[update] {why0} : {updateUrl}"); return null; }
        byte[]? json;
        try { json = fetch(updateUrl); }
        catch (Exception ex) { Log.Error("update check", ex); return null; }
        if (json is null) { Log.Info("[update] version.json absent de la dernière release"); return null; }

        if (publicKeys.Count == 0)
        {
            if (Interlocked.Exchange(ref _unsignedLogged, 1) == 0)
                Log.Info($"[update] {UpdateSignature.ReasonNoKey} : mises à jour vérifiées par leur sha256 seulement");
            LastSignatureRefusal = null;
        }
        else
        {
            var refusal = CheckSignature(updateUrl, json, fetch, publicKeys, out var keyId);
            LastSignatureRefusal = refusal;
            if (refusal is not null) { Log.Info($"[update] mise à jour refusée : {refusal}"); return null; }
            Log.Info($"[update] signature valide (clé {keyId})");
        }

        string text;
        try { text = new UTF8Encoding(false, true).GetString(json).TrimStart('﻿'); }
        catch (Exception ex) { Log.Error("update parse", ex); return null; }
        return Evaluate(updateUrl, text, currentVersion);
    }

    /// <summary>The reason the signature of version.json is refused, or null when it is valid.</summary>
    private static string? CheckSignature(string updateUrl, byte[] json, Func<string, byte[]?> fetch, IReadOnlyList<string> publicKeys, out string? keyId)
    {
        keyId = null;
        var sigUrl = UpdateSignature.SignatureUrl(updateUrl);
        if (RefusedSource(sigUrl) is { } why) return why;
        byte[]? sig;
        try { sig = fetch(sigUrl); }
        catch (Exception ex) { return $"signature indisponible ({ex.GetType().Name})"; }
        var r = UpdateSignature.Verify(json, sig, publicKeys);
        keyId = r.KeyId;
        return r.Ok ? null : r.Reason;
    }

    /// <summary>Reads a fetched version.json (pure, for the tests).</summary>
    internal static UpdateInfo? Evaluate(string updateUrl, string text, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            string remote = GetStr(root, "version");
            if (string.IsNullOrWhiteSpace(remote)) return null;
            var url = ResolveUrl(updateUrl, GetStr(root, "url"));
            var sha = GetStr(root, "sha256");
            bool newer = CompareVt(remote, currentVersion) > 0;
            var refused = RefusedPackage(url, sha);
            if (newer && refused is not null) Log.Info($"[update] version {remote} ignorée : {refused}");
            return new UpdateInfo(
                Available: newer && refused is null,
                Version: remote,
                Url: url,
                Notes: GetStr(root, "notes"),
                Sha256: sha);
        }
        catch (Exception ex) { Log.Error("update parse", ex); return null; }
    }

    /// <summary>Why an update source must not be used, or null when acceptable: only the GitHub
    /// releases of the repository (<see cref="EchoConstants.TrustedUpdatePrefix"/>). Plain http,
    /// other hosts, local and UNC paths are refused: whoever could rewrite settings.json or
    /// version.json must not be able to point Echo at a package of their own.</summary>
    internal static string? RefusedSource(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "adresse vide";
        const string refused = "source refusée (seules les releases GitHub d'Echo sont acceptées)";
        // Checked on the text AND on the parsed address: no escape sequence (%2e%2e), no
        // backslash, query or fragment, no dot segment, then the same scheme, host and path
        // prefix once parsed.
        if (!url.StartsWith(EchoConstants.TrustedUpdatePrefix, StringComparison.OrdinalIgnoreCase)
            || url.IndexOfAny(new[] { '%', '\\', '?', '#' }) >= 0
            || url.Contains("..", StringComparison.Ordinal))
            return refused;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)
            || !Uri.TryCreate(EchoConstants.TrustedUpdatePrefix, UriKind.Absolute, out var trusted)
            || u.Scheme != Uri.UriSchemeHttps
            || !u.IsDefaultPort
            || u.UserInfo.Length > 0
            || !string.Equals(u.Host, trusted.Host, StringComparison.OrdinalIgnoreCase)
            || !u.AbsolutePath.StartsWith(trusted.AbsolutePath, StringComparison.OrdinalIgnoreCase)
            || u.Segments.Any(seg => seg.TrimEnd('/') is "." or ".."))
            return refused;
        return null;
    }

    /// <summary>Why a package must not be installed, or null: the sha256 is MANDATORY (the zip
    /// CRC only catches accidental corruption, not a replaced archive), and the zip must come
    /// from the same GitHub releases as version.json.</summary>
    internal static string? RefusedPackage(string? zipUrl, string? sha256)
    {
        if (string.IsNullOrWhiteSpace(zipUrl)) return "url du paquet absente";
        if (RefusedSource(zipUrl!) is { } why) return why;
        var sha = (sha256 ?? "").Trim();
        if (sha.Length == 0) return "sha256 absent du version.json";
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return "sha256 invalide dans version.json";
        return null;
    }

    // ── download + stage ───────────────────────────────────────────────────────

    /// <summary>Largest package accepted (a release zip is about 100 MB).</summary>
    internal const long MaxPackageBytes = 1L << 30;

    /// <summary>A download fails when no byte arrives for this long (rather than after a total
    /// delay, which a slow connection would exceed).</summary>
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Downloads the update zip to a file, VERIFIES integrity (sha256, mandatory, + zip
    /// CRC via extraction), extracts it into a new random staging folder, and descends into a
    /// single top-level directory if present. Never applies a corrupt/altered archive (MITM /
    /// truncation), nor one that comes without its sha256 or over plain http.
    /// No Authenticode check: the packages are not code-signed (no certificate).</summary>
    public static async Task<string> DownloadAndStageAsync(string zipUrl, string? expectedSha256)
    {
        if (RefusedPackage(zipUrl, expectedSha256) is { } why)
            throw new InvalidOperationException($"mise à jour refusée : {why}");
        var staging = NewStagingDir(Path.GetTempPath());
        var zp = Path.Combine(staging, "update.zip");
        string actual;
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Echo-updater");
            using var headers = new CancellationTokenSource(ReadTimeout);
            using var resp = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, headers.Token);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is > MaxPackageBytes)
                throw new InvalidOperationException("mise à jour refusée : paquet trop gros");
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = new FileStream(zp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            actual = await CopyWithHashAsync(src, dst, MaxPackageBytes, ReadTimeout, CancellationToken.None);
        }
        catch { TryDeleteDir(staging); throw; }
        var expect = expectedSha256!.Trim().ToLowerInvariant();
        if (actual != expect)
        {
            TryDeleteDir(staging);
            throw new InvalidOperationException(
                $"integrity KO: sha256 {actual[..12]}... != expected {expect[..Math.Min(12, expect.Length)]}...");
        }

        // ExtractToDirectory validates each entry's CRC, refuses entries that would land outside
        // the target folder, and throws on a corrupt archive.
        var files = Path.Combine(staging, "files");
        ZipFile.ExtractToDirectory(zp, files, overwriteFiles: false);
        File.Delete(zp);

        var entries = Directory.GetFileSystemEntries(files);
        if (entries.Length == 1 && Directory.Exists(entries[0])) return entries[0];
        return files;
    }

    /// <summary>Copies <paramref name="src"/> to <paramref name="dst"/> and returns the lowercase
    /// hex sha256 of what was copied. Fails when a read brings nothing for
    /// <paramref name="readTimeout"/> or when more than <paramref name="maxBytes"/> arrive.</summary>
    internal static async Task<string> CopyWithHashAsync(Stream src, Stream dst, long maxBytes, TimeSpan readTimeout, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[81920];
        long total = 0;
        while (true)
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
            read.CancelAfter(readTimeout);
            int n;
            try { n = await src.ReadAsync(buf.AsMemory(), read.Token).AsTask().WaitAsync(read.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"téléchargement interrompu : rien reçu pendant {readTimeout.TotalSeconds:F0} s");
            }
            if (n == 0) break;
            total += n;
            if (total > maxBytes) throw new InvalidOperationException("mise à jour refusée : paquet trop gros");
            hash.AppendData(buf, 0, n);
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private const string StagingPrefix = "echo_update";

    /// <summary>Creates a new, empty staging folder with a random name under
    /// <paramref name="tempRoot"/> (no fixed name another process could prepare in advance),
    /// after removing what earlier updates left there.</summary>
    internal static string NewStagingDir(string tempRoot)
    {
        try
        {
            foreach (var old in Directory.EnumerateDirectories(tempRoot, StagingPrefix + "*"))
                TryDeleteDir(old);
        }
        catch { }
        var dir = Path.Combine(tempRoot, $"{StagingPrefix}_{Guid.NewGuid():N}");
        if (Directory.Exists(dir) || File.Exists(dir)) throw new IOException("staging folder already exists");
        Directory.CreateDirectory(dir);
        if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException("staging folder is not empty");
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    /// <summary>True if a non-empty <c>&lt;app_dir&gt;\.previous</c> backup is restorable.</summary>
    public static bool HasBackup(string appDir)
    {
        try
        {
            var b = Path.Combine(appDir, BackupDir);
            return Directory.Exists(b) && Directory.EnumerateFileSystemEntries(b).Any();
        }
        catch { return false; }
    }

    // ── detached applier / rollback ──────────────────────────────────────────────

    /// <summary>Seconds the applier waits for Echo to exit before giving up (the user may
    /// have cancelled the quit: the update is then simply not applied).</summary>
    internal const int ExitWaitSeconds = 180;

    /// <summary>Writes and launches a detached applier .cmd: waits for the app to exit, snapshots
    /// the current install into <c>.previous</c>, robocopies staging over the app dir (retry on
    /// lock), removes staging, relaunches Echo.exe. A failed copy restores <c>.previous</c> and
    /// relaunches the previous version.</summary>
    public static void SpawnApply(string staging, string appDir, int? pid = null)
        => LaunchCmd(BuildApplyScript(staging, appDir, pid ?? Environment.ProcessId), "echo_update_apply");

    /// <summary>Writes and launches a detached rollback .cmd: waits for the app to exit, restores
    /// <c>.previous</c> over the app dir (retry on lock), relaunches Echo.exe.</summary>
    public static void SpawnRollback(string appDir, int? pid = null)
        => LaunchCmd(BuildRollbackScript(appDir, pid ?? Environment.ProcessId), "echo_update_rollback");

    /// <summary>The applier script (pure, for the tests). Robocopy exit codes 0-7 are success
    /// variants; 8 and above mean files were NOT copied (<c>if errorlevel 8</c>).</summary>
    internal static string BuildApplyScript(string staging, string appDir, int pid)
    {
        var exe = Path.Combine(appDir, "Echo.exe");
        var prev = Path.Combine(appDir, BackupDir);
        var xd = string.Join(" ", SkipTop.Select(n => Q(Path.Combine(appDir, n))));

        var sb = ScriptHeader(pid);
        sb.AppendLine($"rmdir /s /q {Q(prev)} 2>nul");                   // keep a single previous
        // backup current install (code + assets) minus heavy/off-code dirs and logs
        sb.AppendLine($"robocopy {Q(appDir)} {Q(prev)} /E /R:2 /W:1 /XD {xd} /XF *.log /NFL /NDL /NJH /NJS /NP >nul");
        sb.AppendLine("if errorlevel 8 goto backupfail");                // no safe backup: do not touch the install
        // apply the staged update (retry locked files as the app finishes closing)
        sb.AppendLine($"robocopy {Q(staging)} {Q(appDir)} /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP >nul");
        sb.AppendLine("if errorlevel 8 goto applyfail");
        sb.AppendLine($"rmdir /s /q {Q(staging)} 2>nul");
        Relaunch(sb, appDir, exe);
        sb.AppendLine("goto done");
        sb.AppendLine(":applyfail");
        // half-copied install: put the previous version back, then start it
        sb.AppendLine($"robocopy {Q(prev)} {Q(appDir)} /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP >nul");
        sb.AppendLine(":backupfail");
        Relaunch(sb, appDir, exe);
        sb.AppendLine(":done");
        sb.AppendLine("del /q \"%~f0\"");
        return sb.ToString();
    }

    internal static string BuildRollbackScript(string appDir, int pid)
    {
        var exe = Path.Combine(appDir, "Echo.exe");
        var prev = Path.Combine(appDir, BackupDir);

        var sb = ScriptHeader(pid);
        sb.AppendLine($"robocopy {Q(prev)} {Q(appDir)} /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP >nul");
        Relaunch(sb, appDir, exe);
        sb.AppendLine(":done");
        sb.AppendLine("del /q \"%~f0\"");
        return sb.ToString();
    }

    /// <summary>
    /// Common head: UTF-8 code page FIRST (the script is written in UTF-8 and cmd.exe reads it
    /// in the OEM code page otherwise, which breaks every accented path, e.g. a profile named
    /// "Hélène"), then wait for the Echo process to be gone (bounded) rather than a fixed delay,
    /// which a slow shutdown (capture being finalised) can exceed.
    /// The script runs from the system folder with PATH reduced to it, so robocopy, tasklist,
    /// find and ping are the system ones and never a file placed in the (writable) install
    /// folder; the user's PATH and the install folder come back for the relaunch.
    /// </summary>
    private static StringBuilder ScriptHeader(int pid)
    {
        var sys = Environment.SystemDirectory;
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("set \"ECHO_USER_PATH=%PATH%\"");
        sb.AppendLine("set \"ECHO_USER_PATHEXT=%PATHEXT%\"");
        sb.AppendLine($"set \"PATH={sys}\"");
        sb.AppendLine("set \"PATHEXT=.COM;.EXE\"");
        sb.AppendLine($"cd /d {Q(sys)}");
        sb.AppendLine("set /a n=0");
        sb.AppendLine(":waitexit");
        sb.AppendLine($"tasklist /FI \"PID eq {pid}\" /NH 2>nul | find \" {pid} \" >nul");
        sb.AppendLine("if errorlevel 1 goto exited");
        sb.AppendLine("set /a n+=1");
        sb.AppendLine($"if %n% geq {ExitWaitSeconds} goto done");      // still running: leave everything as is
        sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
        sb.AppendLine("goto waitexit");
        sb.AppendLine(":exited");
        sb.AppendLine("ping 127.0.0.1 -n 2 >nul");                      // let the last handles close
        return sb;
    }

    /// <summary>Starts Echo again with the user's PATH and the install folder as current folder.</summary>
    private static void Relaunch(StringBuilder sb, string appDir, string exe)
    {
        sb.AppendLine("set \"PATH=%ECHO_USER_PATH%\"");
        sb.AppendLine("set \"PATHEXT=%ECHO_USER_PATHEXT%\"");
        sb.AppendLine($"cd /d {Q(appDir)}");
        sb.AppendLine($"start \"\" {Q(exe)}");
    }

    private static void LaunchCmd(string script, string baseName)
    {
        // Random name, created new (never an existing file or link prepared in advance), and
        // cmd.exe by its full path from the system folder.
        var cmdPath = Path.Combine(Path.GetTempPath(), $"{baseName}_{Guid.NewGuid():N}.cmd");
        using (var f = new FileStream(cmdPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var w = new StreamWriter(f, new UTF8Encoding(false)))
            w.Write(script);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add(cmdPath);
        Process.Start(psi);   // detached: survives our exit (not started in a job object)
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    private static string Q(string p) => "\"" + p.TrimEnd('\\') + "\"";

    /// <summary>
    /// Resolve a RELATIVE zip <paramref name="url"/> ("Echo-5.1.0.zip") against the address of
    /// version.json, so the zip comes from the same release. Only an http(s) version.json
    /// address resolves: a local or network version.json is refused before this point
    /// (<see cref="RefusedSource"/>). Anything else comes back unchanged, and
    /// <see cref="RefusedPackage"/> then refuses what is not a GitHub release address.
    /// </summary>
    internal static string ResolveUrl(string updateUrl, string url)
    {
        if (string.IsNullOrWhiteSpace(url) || IsHttp(url) || Path.IsPathRooted(url) || !IsHttp(updateUrl)) return url;
        try { return new Uri(new Uri(updateUrl), url).ToString(); }
        catch { return url; }
    }

    /// <summary>"4.10.2" → [4,10,2]; compares numerically (shorter is smaller on equal prefix).</summary>
    internal static int CompareVt(string a, string b)
    {
        var va = Vt(a);
        var vb = Vt(b);
        int n = Math.Max(va.Length, vb.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < va.Length ? va[i] : 0;
            int y = i < vb.Length ? vb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    private static int[] Vt(string s)
    {
        var nums = Regex.Matches(s ?? "", @"\d+").Select(m => int.TryParse(m.Value, out var v) ? v : 0).Take(4).ToArray();
        return nums.Length > 0 ? nums : new[] { 0 };
    }

    private static string GetStr(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()
            : "";

    private static bool IsHttp(string url)
        => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Largest version.json or signature file read (both are a few hundred bytes).</summary>
    internal const int MaxManifestBytes = 64 * 1024;

    /// <summary>The exact bytes at <paramref name="url"/> (the signature covers bytes, not a
    /// decoded string), or null on HTTP 404. Only ever called after <see cref="RefusedSource"/>
    /// accepted the address (https, GitHub releases): there is no local-file branch.</summary>
    private static byte[]? ReadRemoteBytes(string url, TimeSpan timeout)
        => ReadRemoteBytesAsync(url, timeout).GetAwaiter().GetResult();

    private static async Task<byte[]?> ReadRemoteBytesAsync(string url, TimeSpan timeout)
    {
        // One deadline for the headers AND the body (HttpClient.Timeout stops at the headers
        // when the body is streamed).
        using var cts = new CancellationTokenSource(timeout);
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Echo-updater");
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is > MaxManifestBytes) throw new InvalidOperationException("manifest too large");
        await using var src = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await src.ReadAsync(buf.AsMemory(), cts.Token).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > MaxManifestBytes) throw new InvalidOperationException("manifest too large");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
