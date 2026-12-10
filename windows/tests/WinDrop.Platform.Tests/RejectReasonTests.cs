using Xunit;

namespace WinDrop.Platform.Tests;

/// <summary>Karşı tarafın <c>reject</c> nedeni → kullanıcıya gösterilen hata kodu (resx anahtarı <c>Err.&lt;Kod&gt;</c>).</summary>
public class RejectReasonTests
{
    [Theory]
    [InlineData("busy", UserErrorCode.RejectBusy)]
    [InlineData("silenced", UserErrorCode.RejectSilenced)]
    [InlineData("rate_limited", UserErrorCode.RejectRateLimited)]
    [InlineData("rate", UserErrorCode.RejectRateLimited)]          // belge/iOS uyuşmazlığı (U12): ikisi de kabul
    [InlineData("RATE_LIMITED", UserErrorCode.RejectRateLimited)]
    [InlineData("no_space", UserErrorCode.RejectNoSpace)]
    [InlineData("timeout", UserErrorCode.RejectTimeout)]
    [InlineData("declined", UserErrorCode.RejectedByPeer)]
    [InlineData("duplicate", UserErrorCode.RejectedByPeer)]
    [InlineData("bad_count", UserErrorCode.RejectedByPeer)]
    [InlineData("meşgul", UserErrorCode.RejectedByPeer)]            // bilinmeyen: ham metin gösterilmez
    [InlineData("", UserErrorCode.RejectedByPeer)]
    [InlineData(null, UserErrorCode.RejectedByPeer)]
    public void Reason_MapsToCode(string? reason, UserErrorCode expected)
    {
        var err = UserError.FromRejectReason(reason);
        var part = Assert.Single(err.Parts);
        Assert.Equal(expected, part.Code);
        Assert.Null(part.Arg);   // ham neden metni arayüze taşınmaz
    }
}
