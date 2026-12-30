namespace RemoteLauncher.Core;

/// <summary>On the host: whose USB devices are taken. The list on Home shows the only other PC as chosen though nobody
/// chose it, so here it is asked.</summary>
public sealed class TabletLaptopStep(Func<string?> chosen, Func<Task<string?>> choose) : ISetupStep
{
    public string Id => "usbip-laptop";
    public string Title => L.ChoosePeer;

    public Task<SetupState> DetectAsync(CancellationToken ct = default) => Task.FromResult(chosen() is { Length: > 0 } laptop
        ? new SetupState(false, $"USB 장치를 보내는 노트북: {laptop}. 받지 않기로 한 장치를 다시 받으려면 노트북을 다시 고르세요.", CanChange: true)
        : new SetupState(true, "USB 장치를 꽂아 쓰는 노트북을 고릅니다. 고른 노트북이 넘기는 장치만 받습니다.", Action: L.ChoosePeer));

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default) =>
        await choose() is { } laptop ? new(true, $"골랐습니다: {laptop}") : new(false, "고르지 않아 바꾸지 않았습니다.");

    public Task<SessionResult> UndoAsync(CancellationToken ct = default) => Task.FromResult(new SessionResult(false, "되돌릴 것이 없습니다. 다른 노트북을 고르세요."));
}
