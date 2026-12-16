using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    public enum MountRowStatus { Mounted, Stopped, External, Detached }
    public enum DriveGroup { NeedsAttention, Connected, NotConnected }
    public enum DriveTone { Good, Warn, Critical, Idle }
    public enum DriveAction { Open, Connect, Disconnect, Reconnect, TryAgain, Edit, Remove, More }

    // Primary is the row's button and Enter; Toggle is Space, null when there is nothing to switch.
    internal sealed record DriveState(DriveGroup Group, string Word, string Detail, DriveTone Tone,
        DriveAction Primary, DriveAction? Toggle);

    // What the Drives page says about a mount, and what can be done with it. No controls here.
    internal static class DriveListModel
    {
        private const string StartsWithWindows = "starts with Windows";

        public static DriveState Describe(Mount m, MountRowStatus status, bool remoteLost, int uploadsPending,
            double bytesPerSecond)
        {
            var uploads = "";
            if (uploadsPending > 0)
            {
                uploads = uploadsPending == 1 ? "1 upload waiting" : $"{uploadsPending} uploads waiting";
                if (status == MountRowStatus.Mounted && bytesPerSecond >= 1024)
                    uploads += ", " + RcloneStatsPoller.FormatRate(bytesPerSecond);
            }

            var retrying = m.RetryAttempt > 0 ? $"reconnecting, try {m.RetryAttempt}" : "";

            return status switch
            {
                MountRowStatus.Detached => new(DriveGroup.NeedsAttention, "Not responding", Join(retrying, uploads),
                    DriveTone.Warn, DriveAction.Reconnect, DriveAction.Disconnect),
                MountRowStatus.External => new(DriveGroup.Connected, "Connected elsewhere", "by another rclone program",
                    DriveTone.Warn, DriveAction.Open, DriveAction.Disconnect),
                MountRowStatus.Mounted => new(DriveGroup.Connected, "Connected",
                    Join(m.AutoMount ? StartsWithWindows : "", uploads),
                    DriveTone.Good, DriveAction.Open, DriveAction.Disconnect),
                _ when remoteLost => new(DriveGroup.NeedsAttention, "Account missing", "not in rclone configuration",
                    DriveTone.Warn, DriveAction.Edit, null),
                _ when m.MountFailed => new(DriveGroup.NeedsAttention, "Couldn't connect", FailureLine(m.FailureReason),
                    DriveTone.Critical, DriveAction.TryAgain, DriveAction.Connect),
                // Between two automatic tries rclone is not running, but the drive is not "Off".
                _ when retrying.Length > 0 => new(DriveGroup.NeedsAttention, "Not responding", retrying,
                    DriveTone.Warn, DriveAction.TryAgain, DriveAction.Connect),
                _ => new(DriveGroup.NotConnected, "Off",
                    m.AutoMount ? StartsWithWindows : "you connect it when you need it",
                    DriveTone.Idle, DriveAction.Connect, DriveAction.Connect)
            };
        }

        // A tile of the Accounts page. The account is in the page header, so the title is the folder.
        public static string TileTitle(Mount m)
        {
            var path = m.RemotePath?.TrimStart('/');
            return string.IsNullOrEmpty(path) ? "Whole drive" : path;
        }

        // The few words after the state on a tile.
        public static string TileDetail(DriveState state, Mount m, int uploadsPending) => state.Word switch
        {
            "Off" => m.AutoMount ? StartsWithWindows : "manual",
            "Not responding" => m.RetryAttempt > 0 ? $"try {m.RetryAttempt}" : "",
            "Connected" => uploadsPending == 0 ? state.Detail
                : uploadsPending == 1 ? "1 upload waiting" : $"{uploadsPending} uploads waiting",
            _ => ""
        };

        // What a tile says where a connected one shows its free space.
        public static string TileNote(DriveState state, Mount m, int uploadsPending) => state.Word switch
        {
            "Connected" => $"Ready in File Explorer as {m.DriveLetter}.",
            "Connected elsewhere" => "Another rclone program connected this letter.",
            "Not responding" =>
                (m.RetryAttempt > 0 || m.AutoMount ? "Reconnecting by itself." : "Reconnect it to use it again.")
                + (uploadsPending == 0 ? ""
                    : uploadsPending == 1 ? " 1 upload is safe on this PC and will finish when it is back."
                    : $" {uploadsPending} uploads are safe on this PC and will finish when it is back."),
            "Account missing" => "Edit the drive and pick another account.",
            "Couldn't connect" => state.Detail == "see Log" ? "The Log page says why." : state.Detail,
            _ => m.AutoMount ? "It connects when Windows starts." : "Connect it when you need it."
        };

        // One redacted line for the row. Redacted before it is cut, so a cut never leaves half a secret.
        private static string FailureLine(string? reason)
        {
            var line = DiagnosticBundle.RedactLogLine(
                string.Join(' ', (reason ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            if (line.Length == 0) return "see Log";
            // Only a bound on a huge message: the row cuts at its own edge when it paints.
            if (line.Length <= 300) return line;
            return line[..(char.IsHighSurrogate(line[298]) ? 298 : 299)] + "…";
        }

        private static readonly Regex LogPrefix = new(
            @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d(\.\d+)?\s+((DEBUG|INFO|NOTICE|ERROR|CRITICAL)\s*:\s*)?");
        private static readonly Regex Problem = new(@"CRITICAL|ERROR|Fatal error|Error:|Failed to");

        // The line of rclone's output that says why it stopped; null when it said nothing.
        internal static string? OutputReason(IReadOnlyList<string> lines)
        {
            var line = lines.LastOrDefault(l => l == RcloneConfigPassword.RefreshHint)
                ?? lines.LastOrDefault(l => Problem.IsMatch(l))
                ?? lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
            return line is null ? null : WithoutLogPrefix(line);
        }

        // rclone starts its log lines with the date, the time and often the level.
        internal static string WithoutLogPrefix(string line) => LogPrefix.Replace(line, "");

        // Output for a window: whole, but with secrets taken out.
        internal static string OutputText(IReadOnlyList<string> lines) =>
            string.Join(Environment.NewLine, lines.Select(DiagnosticBundle.RedactLogLine));

        public static string Title(Mount m)
        {
            // Leading slashes go, as in the rclone argument, so "/" is the whole drive too.
            var path = m.RemotePath?.TrimStart('/');
            return $"{m.RemoteName} / {(string.IsNullOrEmpty(path) ? "whole drive" : path)}";
        }

        public static string ActionText(DriveAction a) => a switch
        {
            DriveAction.Reconnect => "Reconnect now",
            DriveAction.TryAgain => "Try again",
            DriveAction.Edit => "Edit drive…",
            DriveAction.Remove => "Remove drive…",
            _ => a.ToString()
        };

        public static string Summary(IReadOnlyCollection<DriveState> all)
        {
            var connected = all.Count(s => s.Group == DriveGroup.Connected);
            var attention = all.Count(s => s.Group == DriveGroup.NeedsAttention);
            return Join($"{connected} of {all.Count} connected",
                attention == 0 ? "" : $"{attention} {(attention == 1 ? "needs" : "need")} attention");
        }

        public static bool Matches(Mount m, string? query)
        {
            var q = query?.Trim();
            if (string.IsNullOrEmpty(q)) return true;
            return new[] { m.DriveLetter, m.RemoteName, m.RemotePath }
                .Any(s => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
        }

        public static DriveAction? ActionForKey(Keys keyData, DriveState state) => keyData switch
        {
            Keys.Enter => state.Primary,
            Keys.Space => state.Toggle,
            Keys.Delete => DriveAction.Remove,
            Keys.Apps or (Keys.Shift | Keys.F10) => DriveAction.More,
            _ => null
        };

        private static string Join(params string[] parts) =>
            string.Join(" · ", parts.Where(p => p.Length > 0));
    }
}
