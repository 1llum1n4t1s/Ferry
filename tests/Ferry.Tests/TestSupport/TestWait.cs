namespace Ferry.Tests.TestSupport;

/// <summary>条件成立までの 25ms ポーリング待ち。上限までに成立しなければ Assert で失敗する。</summary>
internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> cond, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.True(cond());
    }
}
