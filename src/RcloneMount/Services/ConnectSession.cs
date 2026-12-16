using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RcloneMount.Services
{
    // What the wizard needs from rclone: make, delete, change and test one account.
    public interface IConnectBackend
    {
        // Must throw if an account with this name already exists: it never overwrites one.
        Task CreateAsync(string name, string type, IReadOnlyDictionary<string, string> values);
        Task DeleteAsync(string name);
        // Sets only the settings given; the others stay.
        Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values);
        Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct);
    }

    // Makes the account while the wizard tests it, and takes it back on cancel.
    // It only deletes an account it created itself: the backend refuses to create over an existing one.
    // UI thread only: no ConfigureAwait(false), state is not locked.
    public sealed class ConnectSession(IConnectBackend backend)
    {
        private Task? pending;

        public string? CreatedName { get; private set; }

        public Task<RcloneConfigService.TestConnectionResult> SignInAsync(
            string name, string type, IReadOnlyDictionary<string, string> values, CancellationToken ct)
        {
            if (pending is { IsCompleted: false })
                throw new InvalidOperationException("A sign-in is already running.");
            var run = RunSignInAsync(name, type, values, ct);
            pending = run;
            return run;
        }

        private async Task<RcloneConfigService.TestConnectionResult> RunSignInAsync(
            string name, string type, IReadOnlyDictionary<string, string> values, CancellationToken ct)
        {
            // A retry starts clean: rclone merges settings, so a changed login method would keep the old keys.
            if (CreatedName != null)
            {
                await backend.DeleteAsync(CreatedName);
                CreatedName = null;
            }
            await backend.CreateAsync(name, type, values);
            CreatedName = name;
            // A failed test is returned, not thrown: the account stays so the user can fix and retry.
            var result = await backend.TestAsync(name, ct);
            // pin_host_key is for the first login only: while it is on, rclone also takes any new key type the
            // server offers later. The key it pinned stays in host_keys. If this throws, the test does not count.
            if (result.Success && values.TryGetValue("pin_host_key", out var pin) && pin == "true")
                await backend.UpdateAsync(name, new Dictionary<string, string> { ["pin_host_key"] = "false" });
            return result;
        }

        // Never throws. Waits for a running sign-in first, so an account made after Cancel is not orphaned.
        // If the delete fails, CreatedName stays set so the caller can tell the user which account was left behind.
        public async Task RollbackAsync()
        {
            if (pending != null)
            {
                try { await pending; }
                catch (Exception) { }
            }
            var name = CreatedName;
            if (name == null) return;
            try
            {
                await backend.DeleteAsync(name);
                CreatedName = null;
            }
            catch (Exception)
            {
            }
        }

        // The account is finished: forget it so Rollback does nothing.
        public void Keep() => CreatedName = null;
    }

    public sealed class RcloneConnectBackend(RcloneConfigService service, Func<Func<Task>, Task>? change = null) : IConnectBackend
    {
        // Config writes go through `change` so the app can guard its account list while they run.
        private Task Change(Func<Task> write) => change != null ? change(write) : write();

        public Task CreateAsync(string name, string type, IReadOnlyDictionary<string, string> values) =>
            Change(async () =>
            {
                // `rclone config create` silently replaces an existing account of the same name.
                foreach (var r in await service.ListRemotesAsync())
                    if (r.Name == name)
                        throw new InvalidOperationException($"An account named \"{name}\" already exists.");
                await service.CreateRemoteAsync(name, type, values, obscurePasswords: true);
            });

        public Task DeleteAsync(string name) => Change(() => service.DeleteRemoteAsync(name));

        public Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values) =>
            Change(() => service.UpdateRemoteAsync(name, values, obscurePasswords: true));

        public async Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct)
        {
            var r = await service.TestConnectionAsync(name, TimeSpan.FromSeconds(30), ct);
            // The service reports a user cancel as a failed test ("timed out"): make it a cancel.
            ct.ThrowIfCancellationRequested();
            return r;
        }
    }
}
