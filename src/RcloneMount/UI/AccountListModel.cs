using System;
using System.Collections.Generic;
using System.Linq;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // An account's line in the list: Plain, then Toned in the colour of Tone, then Suffix.
    internal sealed record AccountStatus(string Plain, string Toned, DriveTone Tone, string Suffix)
    {
        public string Text => Plain + Toned + Suffix;
    }

    // What the Accounts page says about an account and the jobs that use it. No controls here.
    internal static class AccountListModel
    {
        public static AccountStatus Status(IReadOnlyList<DriveState> drives, int jobs, string type, bool notInConfig)
        {
            if (drives.Count == 0)
                return new(jobs == 0 ? "No drives" : $"No drives · used by {Count(jobs, "job")}", "", DriveTone.Idle, "");

            var all = Count(drives.Count, "drive") + " · ";
            var suffix = type == "crypt" ? " · encrypted" : "";
            // "1 couldn't connect" among several drives; just the words when there is only one.
            string Of(int n, string what) => drives.Count == 1 ? what : $"{n} {what}";

            if (notInConfig) return new(all, "not in rclone config", DriveTone.Warn, suffix);
            var problems = drives.Where(d => d.Group == DriveGroup.NeedsAttention)
                .OrderByDescending(d => d.Tone == DriveTone.Critical).ToList();
            if (problems.Count > 0)
            {
                var worst = problems[0];
                return new(all, Of(problems.Count(p => p.Word == worst.Word), worst.Word.ToLowerInvariant()), worst.Tone, suffix);
            }
            var connected = drives.Count(d => d.Group == DriveGroup.Connected);
            if (connected == drives.Count) return new("", $"{Count(connected, "drive")} connected", DriveTone.Good, suffix);
            return connected > 0
                ? new(all, $"{connected} connected", DriveTone.Good, suffix)
                : new(all, "off", DriveTone.Idle, suffix);
        }

        // Under the account's name: "<service> · N drives · N jobs use it".
        public static string Subtitle(string service, int drives, int jobs) => string.Join(" · ", new[]
        {
            service,
            drives == 0 ? "no drives" : Count(drives, "drive"),
            jobs == 0 ? "" : $"{Count(jobs, "job")} {(jobs == 1 ? "uses" : "use")} it",
        }.Where(p => p.Length > 0));

        public static bool Uses(TransferJob job, string account) =>
            Names(job.SourceRemote, account) || Names(job.DestRemote, account);

        // "Sync, reads Photos · every day at 02:00": what the job does with this account, and when.
        public static string JobSummary(TransferJob job, string account)
        {
            var reads = Names(job.SourceRemote, account);
            var writes = Names(job.DestRemote, account);
            static string Folder(string? path) =>
                (path ?? "").Trim('/') is { Length: > 0 } folder ? folder : "the whole account";
            var does = job.Operation switch
            {
                "Bisync" => $"reads and writes {Folder(reads ? job.SourcePath : job.DestPath)}",
                "Check" => $"reads {Folder(reads ? job.SourcePath : job.DestPath)}", // a check writes nothing
                _ => string.Join(", ", new[]
                {
                    reads ? $"reads {Folder(job.SourcePath)}" : "",
                    writes ? $"writes {Folder(job.DestPath)}" : "",
                }.Where(p => p.Length > 0)),
            };
            var when = !Schedule.TryParse(job.Schedule, out var parsed, out _) ? "invalid schedule"
                : parsed is null ? "manual" : parsed.Phrase + (job.SchedulePaused ? " · Paused" : "");
            return $"{job.Operation}, {does} · {when}{(job.DryRun ? " · dry-run" : "")}";
        }

        // `active` is the state of the job's queued or running run, if any.
        public static (string Text, bool Failed) JobState(TransferJob job, JobRunState? active) =>
            active == JobRunState.Running ? ("Running now", false)
            : active == JobRunState.Queued ? ("Waiting", false)
            : job.LastRunUtc is null ? ("Not run yet", false)
            : job.LastResultKind?.StartsWith("Failed", StringComparison.Ordinal) == true ? ("Failed", true)
            : job.LastResultKind == "Cancelled" ? ("Cancelled", false)
            : ("Succeeded", false);

        // "name,option=x" is still the account "name".
        private static bool Names(string? remote, string account) =>
            remote?.Split(',')[0] == account;

        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
    }
}
