namespace RemoteLauncher.Core;

/// <summary>Whether the host still lets this laptop in. No login is sent, and a changed certificate is never accepted on its own.</summary>
public static class RepairHint
{
    public static string Never => $"본체와 먼저 페어링하세요. 이미 했다면 본체를 켜 두세요. 자동으로 다시 확인합니다.";
    public const string Unpaired = "본체와의 페어링이 풀린 것 같습니다. 다시 페어링하세요.";
    public static string NewInstall =>
        "본체가 새로 설치된 것 같습니다(인증서가 바뀌었습니다). 다시 페어링하세요.\n"
        + $"지문은 자동으로 받아들이지 않습니다. 본체 런처의 지문과 비교하세요. '인증서가 다르다'고 나오면 {L.ForgetCertificate.Named("를")} 먼저 누르세요.";

    /// <summary>Whether this laptop is still paired, and what to say when it is not. Paired is null when the
    /// host does not answer, which is never taken for a lost pairing.</summary>
    public static async Task<(bool? Paired, string Hint)> LookAsync(
        ISunshineApi api, Func<CancellationToken, Task<bool?>> list, string host, string? knownFingerprint,
        CancellationToken ct = default)
    {
        string now;
        try { now = await api.ReadFingerprintAsync(host, ct); }
        catch (SunshineApiException) { return (null, Never); }
        if (knownFingerprint is not null && now != knownFingerprint) return (false, NewInstall);
        var paired = await list(ct);
        return (paired, paired == false && knownFingerprint is not null ? Unpaired : Never);
    }
}
