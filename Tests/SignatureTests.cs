using RemoteLauncher.Adapters;

namespace RemoteLauncher.Tests;

public class SignatureTests
{
    [Fact]
    public void A_file_without_a_signature_has_no_signer()
    {
        var unsigned = typeof(SignatureTests).Assembly.Location;
        Assert.Null(Signatures.SignerOf(unsigned));
        Assert.False(Signatures.IsSignedBy(unsigned, "Anybody"));
    }
}
