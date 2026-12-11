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

        private static readonly ConcurrentDictionary<int, Icon> dotted = new();

        // The same frame with an amber dot, bottom right. Shared too: one handle per size for the app's life.
        public static Icon Attention(int size) => dotted.GetOrAdd(size, s =>
        {
            using var bitmap = new Bitmap(s, s);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.DrawIcon(Get(s), new Rectangle(0, 0, s, s));
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var dot = new SolidBrush(Theme.TrayAttention);
                g.FillEllipse(dot, s / 2f, s / 2f, s / 2f, s / 2f);
            }
            return Icon.FromHandle(bitmap.GetHicon());
        });

        // All frames, for Form.Icon: WinForms takes the title bar's small frame from it.
        public static Icon Get() => all.Value;

        // The frame for drawing at this many pixels. Shared, so callers must not dispose it.
        public static Icon Get(int size) => sized.GetOrAdd(size, s => new Icon(Get(), s, s));
    }
}
