using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class ShortNameTests
{
    [Theory]
    [InlineData("jo", @"사용자 jo 로그인, (JO) jo.", "사용자 <이름> 로그인, (<이름>) <이름>.")]
    [InlineData("jo", "job enjoy jo2 2jo", "job enjoy jo2 2jo")]
    [InlineData("민수", "민수의 PC, 상대는 민수.", "<이름>의 PC, 상대는 <이름>.")]
    [InlineData("민수", "시민수준 민수르", "시민수준 민수르")]
    public void A_name_of_two_letters_is_hidden_where_it_stands_by_itself(string name, string text, string cleaned) =>
        Assert.Equal(cleaned, Redactor.Clean(text, [name]));

    [Theory]
    [InlineData("PC")]
    [InlineData("본체")]
    [InlineData("10")]
    [InlineData("a")]
    public void Words_the_log_needs_stay(string name)
    {
        const string line = "본체 PC 의 화면: 10 bit, a 1";
        Assert.Equal(line, Redactor.Clean(line, [name]));
    }
}
