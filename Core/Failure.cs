using System.ComponentModel;

namespace RemoteLauncher.Core;

/// <summary>What the window says when something throws. The original text goes to the log only.</summary>
public static class Failure
{
    public static Action<string>? Log;

    /// <summary>The user said no to the administrator prompt.</summary>
    public static bool Declined(Exception ex) => ex is Win32Exception { NativeErrorCode: 1223 };

    public static string Say(Exception ex)
    {
        Log?.Invoke($"오류 원문: {ex.GetType().Name}: {ex.Message}");
        if (Declined(ex)) return "관리자 승인이 취소되었습니다. 다시 시도해 주세요.";
        // Thrown by the launcher itself, already written for the user.
        if (ex is InvalidOperationException && ex.Message.Any(c => c is >= '가' and <= '힣')) return ex.Message;
        return ex switch
        {
            IOException or UnauthorizedAccessException => "파일이 사용 중이거나 접근할 수 없습니다. 잠시 뒤 다시 시도해 주세요.",
            HttpRequestException => "인터넷에 연결하지 못했습니다.",
            _ => $"예상하지 못한 오류입니다. {L.ExportLog.Named("로")} 자세한 내용을 확인할 수 있습니다.",
        };
    }
}
