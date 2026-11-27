using System;
using System.Collections.Concurrent;
using System.Drawing;

namespace RcloneMount.UI
{
    public static class AppIcon
    {
        // app.ico also ships as a resource, so scripts/generate-app-icon.ps1 is the only drawing.
        // Not Icon.ExtractAssociatedIcon: that yields one 32 px frame, so the small drawing never shows.
        private static readonly Lazy<Icon> all = new(() =>
        {
            using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("RcloneMount.app.ico")!;
            return new Icon(stream);
        });

        private static readonly ConcurrentDictionary<int, Icon> sized = new();

        // All frames, for Form.Icon: WinForms takes the title bar's small frame from it.
        public static Icon Get() => all.Value;

        // The frame for drawing at this many pixels. Shared, so callers must not dispose it.
        public static Icon Get(int size) => sized.GetOrAdd(size, s => new Icon(Get(), s, s));
    }
}
