using System.Drawing;
using System.Linq;

namespace RcloneMount.UI
{
    // Icons from the Windows icon fonts: no files to ship. The code points are the same in both fonts.
    internal static class Glyphs
    {
        public const string Drive = "";
        public const string Transfers = "";
        public const string Jobs = "";
        public const string Account = "";
        public const string Log = "";
        public const string Settings = "";
        public const string About = "";
        public const string Add = "";
        public const string Refresh = "";
        public const string More = "";
        public const string Open = "";
        public const string Power = "";
        public const string Retry = "";
        public const string Edit = "";
        public const string Remove = "";
        public const string Folder = "";
        public const string Close = "";
        public const string Search = "";
        public const string Terminal = "";
        public const string Failed = "\uEA39";
        public const string Connected = "\uE930";
        public const string Warning = "\uE7BA";
        public const string ChevronRight = "\uE76C";
        public const string ChevronDown = "\uE70D";
        public const string Calendar = "\uE787";
        public const string Pause = "\uE769";
        public const string Play = "\uE768";
        public const string Key = "\uE8D7";
        public const string Duplicate = "\uE8C8";
        public const string Config = "";

        // Fluent Icons ships with Windows 11; Windows 10 has MDL2 Assets.
        private static readonly string Family =
            FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        public static Font Font(float points) => new(Family, points);
    }
}
