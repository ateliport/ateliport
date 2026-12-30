using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class LanguageTests
{
    // The language is one setting for the whole program, so it is not switched here: that would reach tests
    // running beside this one. What each language says is read from the words themselves.
    [Fact]
    public void Every_word_is_there_in_both_languages()
    {
        Assert.NotEmpty(L.All);
        Assert.All(L.All, w =>
        {
            Assert.NotEmpty(w.Word.English);
            Assert.NotEmpty(w.Word.Korean);
            Assert.DoesNotMatch("[가-힣]", w.Word.English);
        });
    }

    [Fact]
    public void Korean_is_the_language_until_the_app_chooses() => Assert.Equal("원격 시작", (string)L.Connect);

    [Theory]
    [InlineData("Connected.", "원격 중입니다.")]
    [InlineData("Disconnected. USB 장치는 연결하지 않았습니다.", "원격을 끝냈습니다. USB 장치는 연결하지 않았습니다.")]
    [InlineData("Connected. (screen only)", "원격 중입니다. (화면만)")]
    [InlineData("USB devices connected", "USB 장치 연결됨")]
    [InlineData("본체가 온라인이 아닙니다.", "본체가 온라인이 아닙니다.")]
    public void The_log_stays_Korean(string shown, string logged) => Assert.Equal(logged, L.ForLog(shown, Language.English));
}
