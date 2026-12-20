using System.Text.Json;
using Ferry.Services;

namespace Ferry.Tests.Services;

/// <summary>
/// リレー転送経路の撤去後も、旧版ピアが送る offer/answer（route="needRelay" や relayUrl を含む）を
/// 例外なく読み、「直結成功ではない」＝ TCP 失敗として扱えることを固定する。
/// </summary>
public class ConnectionInfoCompatTests
{
    [Fact]
    public void 旧版のneedRelay応答とrelayUrlを含むJSONも例外なく読めて直結成功とは扱われない()
    {
        const string legacyAnswer =
            "{\"ips\":[\"192.168.0.2\"],\"port\":50000,\"connected\":false,\"route\":\"needRelay\"," +
            "\"relayUrl\":\"wss://example.invalid/ferry-relay\",\"nonce\":\"n1\"}";

        var info = JsonSerializer.Deserialize(legacyAnswer, ConnectionInfoJsonContext.Default.ConnectionInfo);

        Assert.NotNull(info);
        Assert.Equal("needRelay", info.Route);
        Assert.NotEqual("direct", info.Route);
        Assert.False(info.Connected);
        Assert.Equal("n1", info.Nonce);
    }

    [Fact]
    public void 送信するConnectionInfoにrelayUrlを含めない()
    {
        var json = JsonSerializer.Serialize(
            new ConnectionInfo { Route = "tcpFailed" },
            ConnectionInfoJsonContext.Default.ConnectionInfo);

        Assert.DoesNotContain("relayUrl", json);
        Assert.Contains("tcpFailed", json);
    }
}
