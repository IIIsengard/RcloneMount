using System;
using System.Collections.Generic;
using System.Globalization;

namespace RcloneMount.Services
{
    public enum SftpFailure { KeyRefused, Unreachable, HostKeyChanged, Other }

    // Settings for a new SFTP account, and what a failed login means.
    public static class SftpAccount
    {
        // New accounts pin the host key at their first login; ConnectSession turns the pin off after it. A key wins over a password.
        public static Dictionary<string, string> Values(string host, int port, string user,
            string? keyFile, string? keyPassphrase, string? password)
        {
            var v = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["host"] = host,
                ["port"] = port.ToString(CultureInfo.InvariantCulture),
                ["user"] = user,
                ["pin_host_key"] = "true",
            };
            if (!string.IsNullOrEmpty(keyFile))
            {
                v["key_file"] = keyFile;
                if (!string.IsNullOrEmpty(keyPassphrase)) v["key_file_pass"] = keyPassphrase;
            }
            else if (!string.IsNullOrEmpty(password)) v["pass"] = password;
            return v;
        }

        public static SftpFailure Classify(string? error)
        {
            if (string.IsNullOrEmpty(error)) return SftpFailure.Other;
            if (Has(error, "unable to authenticate") || Has(error, "no supported methods remain"))
                return SftpFailure.KeyRefused;
            // "did not properly respond" is Windows' connect timeout; "timed out" is the app's own 30 s limit.
            if (Has(error, "i/o timeout") || Has(error, "connection refused") || Has(error, "no such host")
                || Has(error, "unreachable") || Has(error, "actively refused") || Has(error, "did not properly respond")
                || Has(error, "timed out") || Has(error, "no route to host") || Has(error, "connection reset"))
                return SftpFailure.Unreachable;
            // Not "knownhosts" alone: rclone also says it for a key never seen and for a missing file.
            // "no common algorithm for host key": the server no longer offers the type of key that was pinned.
            if (Has(error, "key mismatch") || Has(error, "no common algorithm for host key")
                || (Has(error, "host key") && (Has(error, "changed") || Has(error, "mismatch") || Has(error, "does not match"))))
                return SftpFailure.HostKeyChanged;
            return SftpFailure.Other;
        }

        private static bool Has(string s, string part) => s.Contains(part, StringComparison.OrdinalIgnoreCase);

        // rclone before 1.75 stores pin_host_key but pins nothing. False for a version that cannot be read.
        public static bool IgnoresHostKeyPin(string? rcloneVersion) =>
            UpdateChecker.Compare(UpdateChecker.NormalizeVersion(rcloneVersion ?? ""), "1.75") < 0;

        // null when valid.
        public static string? EndpointError(string host, string portText)
        {
            if (string.IsNullOrWhiteSpace(host)) return "Enter the server's address.";
            if (!int.TryParse(portText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
                || port < 1 || port > 65535)
                return "Port must be a number from 1 to 65535.";
            return null;
        }
    }
}
