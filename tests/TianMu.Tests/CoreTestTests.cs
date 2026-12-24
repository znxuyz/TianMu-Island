using TianMu.Modules.Neishi.Probe;

namespace TianMu.Tests;

public class CoreTestTests
{
    [Fact]
    public void WorkIsDeterministic()
    {
        Assert.Equal(CoreTest.Work(42), CoreTest.Work(42));
        Assert.NotEqual(CoreTest.Work(42), CoreTest.Work(43));
    }

    [Theory]
    [InlineData("10", 2, 5)]
    [InlineData("11", 2, 5)]
    [InlineData("3", 1, 3)]
    public void ApicMapsToPhysicalCore(string apic, int threadsPerCore, int core) =>
        Assert.Equal(core, CoreTest.CoreOfApic(apic, threadsPerCore));

    [Fact]
    public void UnknownApicIsNull() => Assert.Null(CoreTest.CoreOfApic("", 2));

    private static CoreTest.CoreTestLog Log(params CoreResult[] results)
    {
        var log = new CoreTest.CoreTestLog { Started = new DateTime(2026, 12, 25, 9, 0, 0), PerCoreSeconds = 180, Cores = 8, Finished = new DateTime(2026, 12, 25, 9, 30, 0) };
        log.Results.AddRange(results);
        return log;
    }

    [Fact]
    public void SingleBadCoreIsCalledOut()
    {
        var log = Log(new CoreResult(4, 8, 0, 0, 0, 180, true), new CoreResult(5, 10, 6, 0, 0, 180, true), new CoreResult(6, 12, 0, 2, 0, 180, true));
        string text = CoreTest.Summarize(log);
        Assert.Contains("只有核心 5 出問題", text);
        Assert.Contains("另外有 2 筆", text);
        Assert.NotNull(CoreTest.AsFinding(log));
    }

    [Fact]
    public void CrashMidTestIsRemembered()
    {
        var log = Log(new CoreResult(4, 8, 0, 0, 0, 180, true));
        log.Finished = null;
        log.Running = 5;
        log.RunningSince = new DateTime(2026, 12, 25, 9, 15, 0);
        Assert.Contains("測到一半電腦就當機", CoreTest.Summarize(log));
        Assert.Contains("核心 5", CoreTest.AsFinding(log)!.Title);
        Assert.Contains("測試中", CoreTest.Summarize(log, running: true));
    }

    [Fact]
    public void CleanRunHasNoFinding()
    {
        var log = Log(new CoreResult(0, 0, 0, 0, 0, 180, true), new CoreResult(1, 2, 0, 0, 0, 180, true));
        Assert.Null(CoreTest.AsFinding(log));
        Assert.Contains("每顆核心都沒有出錯", CoreTest.Summarize(log));
    }
}
