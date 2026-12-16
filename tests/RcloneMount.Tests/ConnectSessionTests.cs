using RcloneMount.Services;

namespace RcloneMount.Tests;

public class ConnectSessionTests
{
    private static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string> { ["host"] = "h" };

    private sealed class FakeBackend : IConnectBackend
    {
        public List<string> Calls { get; } = new();
        public bool TestSucceeds { get; set; } = true;
        public bool DeleteThrows { get; set; }
        public bool UpdateThrows { get; set; }
        public IReadOnlyDictionary<string, string>? LastUpdate { get; private set; }
        public Func<CancellationToken, Task>? OnTest { get; set; }

        public HashSet<string> Taken { get; } = new();
        public Task? CreateGate { get; set; }
        public string? LastType { get; private set; }
        public IReadOnlyDictionary<string, string>? LastValues { get; private set; }

        public async Task CreateAsync(string name, string type, IReadOnlyDictionary<string, string> values)
        {
            Calls.Add("create:" + name);
            LastType = type;
            LastValues = values;
            if (CreateGate != null) await CreateGate;
            if (Taken.Contains(name)) throw new InvalidOperationException("taken");
        }

        public Task DeleteAsync(string name)
        {
            Calls.Add("delete:" + name);
            return DeleteThrows ? Task.FromException(new IOException("locked")) : Task.CompletedTask;
        }

        public Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values)
        {
            Calls.Add("update:" + name);
            LastUpdate = values;
            return UpdateThrows ? Task.FromException(new IOException("locked")) : Task.CompletedTask;
        }

        public async Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct)
        {
            Calls.Add("test:" + name);
            if (OnTest != null) await OnTest(ct);
            return new RcloneConfigService.TestConnectionResult(TestSucceeds, TimeSpan.Zero, "about", null, null, null,
                TestSucceeds ? null : "denied");
        }
    }

    [Fact]
    public async Task FirstSignIn_CreatesThenTests()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        var r = await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal(new[] { "create:srv", "test:srv" }, b.Calls);
        Assert.Equal("srv", s.CreatedName);
        Assert.Equal("sftp", b.LastType);
        Assert.Same(Values, b.LastValues);
    }

    [Fact]
    public async Task SecondSignInSameName_DeletesThenRecreates()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        b.Calls.Clear();
        await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        Assert.Equal(new[] { "delete:srv", "create:srv", "test:srv" }, b.Calls);
        Assert.Equal("srv", s.CreatedName);
    }

    [Fact]
    public async Task SecondSignInNewName_DeletesOldCreatesNew()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        await s.SignInAsync("old", "sftp", Values, CancellationToken.None);
        b.Calls.Clear();
        await s.SignInAsync("new", "sftp", Values, CancellationToken.None);
        Assert.Equal(new[] { "delete:old", "create:new", "test:new" }, b.Calls);
        Assert.Equal("new", s.CreatedName);
    }

    [Fact]
    public async Task FailedTest_KeepsAccountForRetry_ButRollbackDeletesIt()
    {
        var b = new FakeBackend { TestSucceeds = false };
        var s = new ConnectSession(b);
        var r = await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal("srv", s.CreatedName);
        await s.RollbackAsync();
        Assert.Equal("delete:srv", b.Calls[^1]);
        Assert.Null(s.CreatedName);
    }

    [Fact]
    public async Task Rollback_DeletesOnlyWhatTheSessionCreated_AndOnlyOnce()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        await s.RollbackAsync();
        Assert.Empty(b.Calls);

        await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        await s.RollbackAsync();
        await s.RollbackAsync();
        Assert.Equal(1, b.Calls.Count(c => c == "delete:srv"));

        var b2 = new FakeBackend();
        var s2 = new ConnectSession(b2);
        await s2.SignInAsync("kept", "sftp", Values, CancellationToken.None);
        s2.Keep();
        Assert.Null(s2.CreatedName);
        await s2.RollbackAsync();
        Assert.DoesNotContain("delete:kept", b2.Calls);
    }

    [Fact]
    public async Task CancelDuringTest_ThrowsOperationCanceled_AndRollbackStillWorks()
    {
        using var cts = new CancellationTokenSource();
        var b = new FakeBackend
        {
            OnTest = async ct => { cts.Cancel(); await Task.Delay(Timeout.Infinite, ct); }
        };
        var s = new ConnectSession(b);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.SignInAsync("srv", "sftp", Values, cts.Token));
        Assert.Equal("srv", s.CreatedName);
        await s.RollbackAsync();
        Assert.Equal("delete:srv", b.Calls[^1]);
    }

    [Fact]
    public async Task RollbackWhenDeleteThrows_DoesNotThrow()
    {
        var b = new FakeBackend { DeleteThrows = true };
        var s = new ConnectSession(b);
        await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        await s.RollbackAsync();
        Assert.Equal("srv", s.CreatedName);
    }

    [Fact]
    public async Task SignInNewName_WhenOldDeleteThrows_Propagates_AndKeepsOldName()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        await s.SignInAsync("old", "sftp", Values, CancellationToken.None);
        b.DeleteThrows = true;
        await Assert.ThrowsAsync<IOException>(() => s.SignInAsync("new", "sftp", Values, CancellationToken.None));
        Assert.Equal("old", s.CreatedName);
        Assert.DoesNotContain("create:new", b.Calls);
    }

    [Fact]
    public async Task CreateThrowsForTakenName_LeavesCreatedNameNull_AndRollbackDeletesNothing()
    {
        var b = new FakeBackend();
        b.Taken.Add("mine");
        var s = new ConnectSession(b);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.SignInAsync("mine", "sftp", Values, CancellationToken.None));
        Assert.Null(s.CreatedName);
        await s.RollbackAsync();
        Assert.DoesNotContain("delete:mine", b.Calls);
    }

    [Fact]
    public async Task RecreateWhenCreateThrows_ForgetsTheDeletedAccount()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        await s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        b.Taken.Add("srv");
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.SignInAsync("srv", "sftp", Values, CancellationToken.None));
        Assert.Null(s.CreatedName);
    }

    [Fact]
    public async Task RollbackDuringCreate_WaitsThenDeletesTheNewAccount()
    {
        var gate = new TaskCompletionSource();
        var b = new FakeBackend { CreateGate = gate.Task };
        var s = new ConnectSession(b);
        var signIn = s.SignInAsync("srv", "sftp", Values, CancellationToken.None);
        var rollback = s.RollbackAsync();
        Assert.False(rollback.IsCompleted);
        gate.SetResult();
        await rollback;
        await signIn;
        Assert.Equal("delete:srv", b.Calls.Single(c => c.StartsWith("delete:")));
        Assert.Null(s.CreatedName);
    }

    [Fact]
    public async Task SignInWhileAnotherIsRunning_Throws()
    {
        var gate = new TaskCompletionSource();
        var b = new FakeBackend { CreateGate = gate.Task };
        var s = new ConnectSession(b);
        var first = s.SignInAsync("a", "sftp", Values, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.SignInAsync("b", "sftp", Values, CancellationToken.None));
        gate.SetResult();
        await first;
        Assert.DoesNotContain("create:b", b.Calls);
    }

    // pin_host_key is for one login: left on, rclone takes any new key type the server offers later.
    private static readonly IReadOnlyDictionary<string, string> Pinned = new Dictionary<string, string> { ["host"] = "h", ["pin_host_key"] = "true" };

    [Fact]
    public async Task APassedTest_TurnsThePinOff_AndKeepsTheRest()
    {
        var b = new FakeBackend();
        var s = new ConnectSession(b);
        var r = await s.SignInAsync("srv", "sftp", Pinned, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal(new[] { "create:srv", "test:srv", "update:srv" }, b.Calls);
        Assert.Equal(new Dictionary<string, string> { ["pin_host_key"] = "false" }, b.LastUpdate); // host_keys is not touched
    }

    [Fact]
    public async Task AFailedTest_LeavesThePinOn()
    {
        var b = new FakeBackend { TestSucceeds = false };
        var s = new ConnectSession(b);
        await s.SignInAsync("srv", "sftp", Pinned, CancellationToken.None);
        Assert.DoesNotContain("update:srv", b.Calls);
    }

    [Fact]
    public async Task WhenThePinCannotBeTurnedOff_TheTestDoesNotPass_AndRollbackStillDeletes()
    {
        var b = new FakeBackend { UpdateThrows = true };
        var s = new ConnectSession(b);
        await Assert.ThrowsAsync<IOException>(() => s.SignInAsync("srv", "sftp", Pinned, CancellationToken.None));
        Assert.Equal("srv", s.CreatedName);
        await s.RollbackAsync();
        Assert.Equal("delete:srv", b.Calls[^1]);
    }
}
