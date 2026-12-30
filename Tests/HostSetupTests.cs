using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class HostSetupTests
{
    sealed class Api(string? print) : ISunshineApi
    {
        public Task<string> ReadFingerprintAsync(string host, CancellationToken ct = default) =>
            print is null ? throw new SunshineApiException(SunshineApiError.Unreachable) : Task.FromResult(print);
        public Task<bool> HasAccountAsync(string host, string fingerprint, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> VersionAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SubmitPinAsync(string host, string fingerprint, SunshineLogin login, string pin, string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> CreateAccountAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("AA", true, true, nameof(RepairHint.Never))]
    [InlineData("AA", false, false, nameof(RepairHint.Unpaired))]
    [InlineData("BB", true, false, nameof(RepairHint.NewInstall))]
    [InlineData("AA", null, null, nameof(RepairHint.Never))]
    [InlineData(null, false, null, nameof(RepairHint.Never))]   // the host does not answer
    public async Task A_lost_pairing_is_told_apart_from_a_host_that_is_off(string? now, bool? listed, bool? expected, string hint) =>
        Assert.Equal((expected, hint switch { nameof(RepairHint.Never) => RepairHint.Never, nameof(RepairHint.Unpaired) => RepairHint.Unpaired, _ => RepairHint.NewInstall }), await RepairHint.LookAsync(new Api(now), _ => Task.FromResult(listed), "h", "AA"));
}
