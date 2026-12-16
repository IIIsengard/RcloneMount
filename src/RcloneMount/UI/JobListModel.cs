using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    public enum JobGroup { NeedsAttention, Running, Scheduled, Paused, Manual }
    public enum JobTone { Good, Warn, Critical, Running, Idle }
    public enum JobAction { Run, Stop, Edit, More, Remove }

    // Result and Schedule are the two lines under the route; Word is the state, spoken and shown by the tile.
    internal sealed record JobState(JobGroup Group, string Word, JobTone Tone, string Schedule, string Result,
        JobTone ResultTone, JobAction Primary, string PrimaryText);

    // What the Jobs page says about a saved job, and what the keys do. No controls here.
    internal static class JobListModel
    {
        private const string RunText = "Run…"; // opens the dialog, which asks before anything destructive
        private const string Missing = "Not running: account \"{0}\" is no longer in the rclone configuration. Edit to pick one.";

        // active: the job's queued or running run, if any. reason: why its last run failed, already redacted.
        public static JobState Describe(TransferJob job, JobRun? active, string? reason, DateTimeOffset now)
        {
            var schedule = job.Schedule?.Trim() ?? "";
            var valid = Schedule.TryParse(schedule, out var parsed, out _);
            var paused = parsed is not null && job.SchedulePaused;
            var words = parsed is null ? valid ? "manual" : "invalid schedule: " + schedule
                : parsed.Phrase + (paused ? " · Paused" : Next(job, now));
            var (result, resultTone) = LastResult(job, reason, now.UtcDateTime);

            if (active?.State == JobRunState.Running)
                return new(JobGroup.Running, "Running now", JobTone.Running, words,
                    (active.StartedUtc is { } t ? "Started " + TransferCard.Ago(t, now.UtcDateTime) : "Starting…")
                    + (active.Scheduled ? " by its schedule" : ""), JobTone.Running, JobAction.Stop, "Stop");
            if (active?.State == JobRunState.Queued)
                return new(JobGroup.Running, "Waiting", JobTone.Idle, words,
                    "Waiting for its turn. One job runs at a time.", JobTone.Idle, JobAction.Stop, "Cancel");
            if (job.DeletedRemote() is { } gone)
                return new(JobGroup.NeedsAttention, "Account missing", JobTone.Warn, "stopped",
                    string.Format(Missing, gone), JobTone.Warn, JobAction.Edit, "Edit…");
            if (!valid)
                return new(JobGroup.NeedsAttention, "Schedule invalid", JobTone.Warn, words, result, resultTone, JobAction.Run, RunText);
            if (resultTone == JobTone.Critical)
                return new(JobGroup.NeedsAttention, "Failed", JobTone.Critical, words, result, resultTone, JobAction.Run, RunText);
            var (group, word) = parsed is null ? (JobGroup.Manual, "Manual")
                : paused ? (JobGroup.Paused, "Paused") : (JobGroup.Scheduled, "Scheduled");
            return new(group, word, JobTone.Idle, words, result, resultTone, JobAction.Run, RunText);
        }

        private static (string Text, JobTone Tone) LastResult(TransferJob job, string? reason, DateTime nowUtc)
        {
            if (job.LastRunUtc is not { } at) return ("Not run yet", JobTone.Idle);
            var ago = TransferCard.Ago(at, nowUtc);
            var kind = job.LastResultKind ?? "";
            if (kind.StartsWith("Failed", StringComparison.Ordinal))
            {
                // The time goes between what failed and why.
                var why = TransferCard.Failure(kind, reason, "\n").Split('\n', 2);
                return ($"{why[0]}, {ago}" + (why.Length < 2 ? "" : ": " + why[1]), JobTone.Critical);
            }
            if (kind == "Cancelled") return ($"Cancelled {ago}", JobTone.Idle);
            return ($"Succeeded{(kind.Contains("dry-run") ? " (dry-run)" : "")} {ago}", JobTone.Good);
        }

        // Weekday and time, no "today": that goes stale after midnight until the page is refreshed.
        private static string Next(TransferJob job, DateTimeOffset now)
        {
            if (Schedule.NextRunOf(job, now) is not { } next) return "";
            var left = next - now;
            if (left <= TimeSpan.Zero) return " · due now";
            if (left < TimeSpan.FromHours(1)) return $" · next in {Math.Max(1, (int)Math.Round(left.TotalMinutes))} min";
            if (left < TimeSpan.FromHours(24)) return $" · next in {(int)Math.Round(left.TotalHours)} h";
            return " · next " + next.ToLocalTime().ToString(left < TimeSpan.FromDays(6) ? "ddd HH:mm" : "ddd d MMM HH:mm");
        }

        public static string GroupName(JobGroup group) => group switch
        {
            JobGroup.NeedsAttention => "Needs attention",
            JobGroup.Running => "Running now",
            JobGroup.Scheduled => "Scheduled",
            JobGroup.Paused => "Paused",
            _ => "Manual",
        };

        public static string Summary(IReadOnlyCollection<JobState> all) =>
            $"{all.Count} {(all.Count == 1 ? "job" : "jobs")} · {all.Count(s => s.Tone == JobTone.Running)} running"
            + $" · {all.Count(s => s.Word == "Failed")} failed"
            + (all.Count(s => s.Group == JobGroup.Paused) is > 0 and var paused ? $" · {paused} paused" : "");

        // As its runs read it: BuildSpecFromSaved.
        public static bool PermanentDelete(TransferJob job) =>
            job.HardDelete && Services.HardDeletePolicy.Applies(MainForm.ParseOp(job.Operation));

        // The row is painted, so screen readers get this.
        public static string Spoken(TransferJob job, JobState s) =>
            $"{(string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job)" : job.Name)}, {s.Word}"
            + (PermanentDelete(job) ? ", permanent delete" : "") + $", {s.Schedule}, {s.Result}";

        public static JobAction? ActionForKey(Keys keyData, JobState state) => keyData switch
        {
            Keys.Enter => state.Primary,
            Keys.Delete => JobAction.Remove,
            Keys.Apps or (Keys.Shift | Keys.F10) => JobAction.More,
            _ => null,
        };
    }
}
