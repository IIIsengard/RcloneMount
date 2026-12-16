using System.Collections.Generic;
using System.Linq;

namespace RcloneMount.Services
{
    // One file action, in rclone's own words: "Copied"/"Deleted" when done, "copy"/"delete" in a dry-run.
    public sealed record FileAction(string Verb, string Path);

    // What one run has done, or in a dry-run would do. Written from rclone's output thread and read
    // by the job's card, hence the lock. Bounded: a big job touches far more files than a card can list.
    public sealed class RunActivity
    {
        internal const int RecentCap = 30, PlannedCap = 1000;

        private readonly object gate = new();
        private readonly LinkedList<FileAction> recent = new(); // newest first
        private readonly List<FileAction> deletes = new(), others = new(); // capped apart
        private int plannedTotal, plannedDeletes;

        public IReadOnlyList<FileAction> Recent { get { lock (gate) return recent.ToArray(); } }
        public IReadOnlyList<FileAction> Planned { get { lock (gate) return deletes.Concat(others).ToArray(); } } // deletes first
        public int PlannedDeletes { get { lock (gate) return plannedDeletes; } }
        public int PlannedTotal { get { lock (gate) return plannedTotal; } }

        internal void Done(string verb, string path)
        {
            lock (gate)
            {
                recent.AddFirst(new FileAction(verb, path));
                if (recent.Count > RecentCap) recent.RemoveLast();
            }
        }

        internal void Plan(string verb, string path)
        {
            lock (gate)
            {
                plannedTotal++;
                var list = others;
                if (verb == "delete") { plannedDeletes++; list = deletes; }
                if (list.Count < PlannedCap) list.Add(new FileAction(verb, path));
            }
        }
    }
}
