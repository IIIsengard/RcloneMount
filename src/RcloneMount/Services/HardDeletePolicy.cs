using System;
using System.Collections.Generic;
using System.Linq;
using RcloneMount.Models;

namespace RcloneMount.Services
{
    internal enum DeleteSupport { Option, AlreadyPermanent, None, Unknown }

    // One backend type under one side of a transfer. Type is null when it cannot be determined.
    internal sealed record DeleteSide(bool IsSource, string Remote, string? Type, DeleteSupport Support);

    // Which sides of a transfer delete files, and the rclone flags that make them delete for good
    // (checked with rclone 1.76.0). The flags must never reach bisync: they rename its history.
    internal static class HardDeletePolicy
    {
        private static readonly Dictionary<string, string> Flags = new(StringComparer.Ordinal)
        {
            ["mega"] = "--mega-hard-delete",
            ["onedrive"] = "--onedrive-hard-delete",
            ["b2"] = "--b2-hard-delete",
            ["jottacloud"] = "--jottacloud-hard-delete",
            ["yandex"] = "--yandex-hard-delete",
            ["drime"] = "--drime-hard-delete",
            ["quatrix"] = "--quatrix-hard-delete",
            ["sugarsync"] = "--sugarsync-hard-delete",
            ["drive"] = "--drive-use-trash=false",
            ["pikpak"] = "--pikpak-use-trash=false",
        };

        internal static bool Applies(TransferOperation op) =>
            op is TransferOperation.Copy or TransferOperation.Sync or TransferOperation.Move;

        // `otherConfig`: the run reads a config other than the one `remotes` came from.
        internal static IReadOnlyList<DeleteSide> Sides(TransferOperation op, string sourceRemote, string destRemote,
            IReadOnlyCollection<RcloneRemote> remotes, IReadOnlyCollection<string> flags, bool otherConfig)
        {
            if (!Applies(op)) return Array.Empty<DeleteSide>();
            IEnumerable<DeleteSide> Side(bool isSource, string remote)
            {
                var named = !string.IsNullOrEmpty(remote) && remote[0] != ':';
                var types = otherConfig && named ? new string?[] { null } : RcloneConfigService.LeafTypes(remote, remotes, flags);
                return types.Select(type => new DeleteSide(isSource, remote, type, SupportFor(type)));
            }
            var dest = Side(false, destRemote);
            return (op == TransferOperation.Move ? Side(true, sourceRemote).Concat(dest) : dest).ToList();
        }

        internal static IReadOnlyList<string> Args(IReadOnlyList<DeleteSide> sides) =>
            sides.Where(s => s.Support == DeleteSupport.Option).Select(s => Flags[s.Type!]).Distinct().ToList();

        // Typed flags follow the job's on the command line and the last one wins: does one undo this type's flag?
        internal static bool TurnedOff(string type, IEnumerable<string> typed)
        {
            var name = Flags[type].Split('=')[0];
            if (typed.LastOrDefault(f => f.Split('=')[0] == name) is not { } last) return false;
            var on = !(last.Split('=', 2) is [_, "0" or "f" or "F" or "false" or "FALSE" or "False"]);
            return on == name.EndsWith("-use-trash", StringComparison.Ordinal); // trash on, or hard delete off
        }

        private static DeleteSupport SupportFor(string? type) => type switch
        {
            null => DeleteSupport.Unknown,
            "sftp" or "local" => DeleteSupport.AlreadyPermanent,
            _ => Flags.ContainsKey(type) ? DeleteSupport.Option : DeleteSupport.None,
        };
    }
}
