using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace RcloneMount.Services
{
    public enum SshKeyKind { Private, PublicKey, PuttyKey, NotAKey, Unreadable }

    // Message is "" for Private (encrypted or not); otherwise text the wizard shows as is.
    public sealed record SshKeyCheck(SshKeyKind Kind, bool Encrypted, string Message);

    // Judges a key file by its first line, never by its extension. Reads at most 16 KB.
    public static class SshKeyInspector
    {
        private const int MaxRead = 16384;
        private const string PublicMsg = "This is the public half. Pick the file without .pub at the end.";
        private const string PuttyMsg = "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key.";
        private const string NotKeyMsg = "This does not look like an SSH private key.";

        private static readonly SshKeyCheck NotAKey = new(SshKeyKind.NotAKey, false, NotKeyMsg);
        private static readonly SshKeyCheck Unreadable = new(SshKeyKind.Unreadable, false, "This file cannot be read.");

        public static SshKeyCheck Inspect(string path)
        {
            string text;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buf = new byte[MaxRead];
                int n = 0, got;
                while (n < MaxRead && (got = fs.Read(buf, n, MaxRead - n)) > 0) n += got;
                text = Encoding.UTF8.GetString(buf, 0, n).TrimStart('\uFEFF');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Unreadable;
            }

            var lines = text.Split('\n');
            int i = 0;
            while (i < lines.Length && lines[i].Trim().Length == 0) i++;
            if (i == lines.Length) return NotAKey;
            var first = lines[i].Trim();

            if (first.StartsWith("PuTTY-User-Key-File-", StringComparison.Ordinal))
                return new(SshKeyKind.PuttyKey, false, PuttyMsg);
            if (IsPublicLine(first))
                return new(SshKeyKind.PublicKey, false, PublicMsg);

            if (first == "-----BEGIN OPENSSH PRIVATE KEY-----")
                return OpenSsh(lines, i + 1);
            if (first == "-----BEGIN ENCRYPTED PRIVATE KEY-----")
                return new(SshKeyKind.Private, true, "");
            if (first.StartsWith("-----BEGIN ", StringComparison.Ordinal) && first.EndsWith("PRIVATE KEY-----", StringComparison.Ordinal))
            {
                bool enc = false;
                for (int j = i + 1; j < lines.Length; j++)
                {
                    var l = lines[j].Trim();
                    if (l.StartsWith("Proc-Type:", StringComparison.OrdinalIgnoreCase)) { enc = l.Contains("ENCRYPTED", StringComparison.OrdinalIgnoreCase); break; }
                    if (l.Length == 0 || !l.Contains(':')) break; // headers end at the first body line
                }
                return new(SshKeyKind.Private, enc, "");
            }
            return NotAKey;
        }

        private static bool IsPublicLine(string line) =>
            line.StartsWith("ssh-", StringComparison.Ordinal)
            || line.StartsWith("ecdsa-sha2-", StringComparison.Ordinal)
            || line.StartsWith("sk-ssh-", StringComparison.Ordinal)
            || line.StartsWith("sk-ecdsa-", StringComparison.Ordinal)
            || line.StartsWith("---- BEGIN SSH2 PUBLIC KEY", StringComparison.Ordinal)
            || line.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal);

        // Body starts "openssh-key-v1\0", then a length-prefixed cipher name ("none" = not encrypted).
        private static SshKeyCheck OpenSsh(string[] lines, int from)
        {
            var sb = new StringBuilder();
            for (int j = from; j < lines.Length && sb.Length < 128; j++)
            {
                var l = lines[j].Trim();
                if (l.StartsWith("-----", StringComparison.Ordinal)) break;
                sb.Append(l);
            }
            int len = sb.Length / 4 * 4; // decode whole quartets only: the read may cut the body
            try
            {
                var raw = Convert.FromBase64String(sb.ToString(0, len));
                var magic = Encoding.ASCII.GetBytes("openssh-key-v1\0");
                if (raw.Length < magic.Length + 4 || !raw.AsSpan(0, magic.Length).SequenceEqual(magic)) return NotAKey;
                int o = magic.Length;
                uint n = ((uint)raw[o] << 24) | ((uint)raw[o + 1] << 16) | ((uint)raw[o + 2] << 8) | raw[o + 3];
                if (n > 64 || o + 4 + n > raw.Length) return NotAKey;
                var cipher = Encoding.ASCII.GetString(raw, o + 4, (int)n);
                return new(SshKeyKind.Private, cipher != "none", "");
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                return NotAKey; // a corrupt body never crashes the wizard
            }
        }

        // The sibling .pub file if there is one, else ask ssh-keygen (only works for unencrypted keys).
        public static string? PublicKeyFor(string privateKeyPath)
        {
            try
            {
                var pub = privateKeyPath + ".pub";
                if (File.Exists(pub))
                {
                    foreach (var l in File.ReadLines(pub))
                        if (l.Trim().Length > 0) return l.Trim();
                }
                return Derive(privateKeyPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        private static string? Derive(string path)
        {
            try
            {
                var psi = new ProcessStartInfo("ssh-keygen")
                {
                    ArgumentList = { "-y", "-P", "", "-f", path },
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                };
                using var p = Process.Start(psi);
                if (p is null) return null;
                p.StandardInput.Close();
                var err = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(5000))
                {
                    try { p.Kill(true); p.WaitForExit(); } catch { /* already gone */ }
                    return null;
                }
                if (p.ExitCode != 0) return null;
                var line = outTask.Result.Split('\n')[0].Trim();
                return line.Length > 0 ? line : null;
            }
            catch (Exception)
            {
                return null; // no ssh-keygen on this PC, or the run failed
            }
        }
    }
}
