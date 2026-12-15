using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RcloneMount.Services
{
    // What the wizard needs from rclone: make, change, delete and test one account.
    public interface IConnectBackend
    {
        Task CreateAsync(string name, string type, IReadOnlyDictionary<string, string> values);
        Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values);
        Task DeleteAsync(string name);
        Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct);
    }

    // Makes the account while the wizard tests it, and takes it back on cancel.
    // It only ever touches the one account it created itself.
    public sealed class ConnectSession(IConnectBackend backend)
    {
        public string? CreatedName { get; private set; }

        public async Task<RcloneConfigService.TestConnectionResult> SignInAsync(
            string name, string type, IReadOnlyDictionary<string, string> values, CancellationToken ct)
        {
            if (CreatedName == name)
            {
                await backend.UpdateAsync(name, values);
            }
            else
            {
                if (CreatedName != null)
                {
                    await backend.DeleteAsync(CreatedName);
                    CreatedName = null;
                }
                await backend.CreateAsync(name, type, values);
                CreatedName = name;
            }
            // A failed test is returned, not thrown: the account stays so the user can fix and retry.
            return await backend.TestAsync(name, ct);
        }

        // Never throws. If the delete fails, CreatedName stays set so the caller can tell the user
        // which account was left behind.
        public async Task RollbackAsync()
        {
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
            Change(() => service.CreateRemoteAsync(name, type, values, obscurePasswords: true));

        public Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values) =>
            Change(() => service.UpdateRemoteAsync(name, values, obscurePasswords: true));

        public Task DeleteAsync(string name) => Change(() => service.DeleteRemoteAsync(name));

        public Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct) =>
            service.TestConnectionAsync(name, TimeSpan.FromSeconds(30), ct);
    }
}
