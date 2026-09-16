using System.IO;
using ABLyrics.App.Services;
using Xunit;

namespace ABLyrics.App.Tests;

public class ProgressAuditLoggerTests
{
    [Fact]
    public void FormatLine_ContainsAllFields()
    {
        var line = ProgressAuditLogger.FormatLine(
            now: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            anchorPositionMs: 90300,
            lastUpdatedAt: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            computedMs: 93450,
            rawPositionMs: 94800,
            rawLastUpdatedAt: new DateTimeOffset(2026, 9, 16, 2, 0, 0, TimeSpan.Zero),
            isPlaying: true,
            trackId: "spotify.exe|a|b",
            line: "你好");

        Assert.Contains("\"computed\":93450", line);
        Assert.Contains("\"rawPosition\":94800", line);
        Assert.Contains("\"isPlaying\":true", line);
        Assert.Contains("\"dev\":1350", line);   // 94800 - 93450
    }

    [Fact]
    public void FormatLine_EscapesQuotesInLyric()
    {
        var line = ProgressAuditLogger.FormatLine(
            DateTimeOffset.UnixEpoch, 0, DateTimeOffset.UnixEpoch, 0,
            0, DateTimeOffset.UnixEpoch, false, "", "he said \"hi\"");
        Assert.Contains("\\\"hi\\\"", line);
    }

    [Fact]
    public void Write_DoesNotThrow_OnAnyPath()
    {
        // 审计日志失败绝不影响播放；这里只验证不抛异常
        var ex = Record.Exception(() => ProgressAuditLogger.Write("{\"probe\":true}"));
        Assert.Null(ex);
    }

    [Fact]
    public void Write_AppendsToDefaultPath_UnderDebug()
    {
        // 验证 Debug 构建下写盘确实生效（真机验证依赖此链路）
        ProgressAuditLogger.Write("{\"smoke\":1}");

        var path = ProgressAuditLogger.DefaultPath;
        Assert.True(File.Exists(path), $"expected audit log at {path}");
        Assert.Contains("{\"smoke\":1}", File.ReadAllText(path));
    }
}
