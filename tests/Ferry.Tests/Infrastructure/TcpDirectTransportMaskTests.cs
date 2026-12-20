using Ferry.Infrastructure;

namespace Ferry.Tests.Infrastructure;

/// <summary>
/// TCP 直結の接続失敗で投げる例外文に、接続先 IP が平文で入らないことを固定する。
/// 呼び出し側 (ConnectionService) はこの例外文をそのまま Warning ログへ出すため、
/// runbook の「ログ内の IP はマスク済み」の契約を transport 側で守る必要がある。
/// </summary>
public class TcpDirectTransportMaskTests
{
    [Theory]
    // ポリシーで弾かれる宛先なので実接続は試行されず、即座に失敗する。
    [InlineData("127.0.0.1", "127.0.0.x")]
    [InlineData("169.254.169.254", "169.254.169.x")]
    public async Task ConnectAsyncの失敗例外文はIPを伏せる(string ip, string masked)
    {
        using var transport = new TcpDirectTransport();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.ConnectAsync([ip], 50000, TestContext.Current.CancellationToken));

        Assert.DoesNotContain(ip, ex.Message);
        Assert.Contains(masked, ex.Message);
        Assert.Contains(":50000", ex.Message);
    }
}
