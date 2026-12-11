using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RcloneMount.Models
{
    public class Mount
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string RemoteName { get; set; } = string.Empty;
        public string RemotePath { get; set; } = string.Empty;
        public string DriveLetter { get; set; } = string.Empty;
        public string VfsCacheMode { get; set; } = "full";
        public string ExtraFlags { get; set; } = string.Empty;
        // VFS cache limits. Empty = no flag, so rclone's own default applies (cache in its
        // default folder, no size cap, no free-space floor). Sizes use rclone's form: 10G, 500M, off.
        public string CacheDir { get; set; } = string.Empty;
        public string VfsCacheMaxSize { get; set; } = string.Empty;
        public string VfsCacheMinFreeSpace { get; set; } = string.Empty;
        public bool AutoMount { get; set; }
        // The user unmounted it: nothing automatic mounts it again this session, until they ask to mount it.
        [JsonIgnore] public bool UnmountedByUser { get; set; }
        // The last start failed, or rclone exited by itself: an idle auto-mount shows "Failed" until it is
        // started again or the user unmounts or edits it.
        [JsonIgnore] public bool MountFailed { get; set; }
        // Why it failed, as it was said: DriveListModel redacts and shortens it before it is shown.
        [JsonIgnore] public string? FailureReason { get; set; }
        // The automatic reconnect now waiting or running; 0 when there is none.
        [JsonIgnore] public int RetryAttempt { get; set; }
        // What rclone last printed before it exited by itself.
        [JsonIgnore] public IReadOnlyList<string>? RcloneOutput { get; set; }

        // A copy to save with another letter, leaving the live object alone.
        public Mount WithDriveLetter(string letter)
        {
            var copy = (Mount)MemberwiseClone();
            copy.DriveLetter = letter;
            return copy;
        }
    }
}
