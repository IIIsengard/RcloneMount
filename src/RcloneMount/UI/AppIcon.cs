using System;
using System.Drawing;

namespace RcloneMount.UI
{
    public static class AppIcon
    {
        private static Icon? cached;

        public static Icon Get()
        {
            if (cached is not null) return cached;
            // Prefer the real app.ico embedded in the exe via <ApplicationIcon>.
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    var extracted = Icon.ExtractAssociatedIcon(exe);
                    if (extracted is not null)
                    {
                        cached = extracted;
                        return cached;
                    }
                }
            }
            catch { }
            cached = Embedded();
            return cached;
        }

        // app.ico also ships as a resource, so scripts/generate-app-icon.ps1 is the only drawing.
        internal static Icon Embedded()
        {
            using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("RcloneMount.app.ico")!;
            return new Icon(stream, 32, 32);
        }
    }
}
