using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class StructuredRecognitionTests
{
    [Fact]
    public void UpgradingVersionThreeRetainsLegacyActivitiesAndUnlinkedEvents()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p16-v3-{Guid.NewGuid():N}.db");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                HistorySchema.Upgrade(connection, targetVersion: 3);
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO activities VALUES ('legacy', 1, 2, 'UTC', 'Manual', 'Study', '旧活动', 'Completed', 2, 1);
                    INSERT INTO capture_events VALUES ('event', 1, 'UTC', 'Sample', 'Screenshot', 'editor', 'screen', NULL);
                    """;
                command.ExecuteNonQuery();
            }

            var history = new SqliteHistory(path);
            var activity = Assert.IsType<ActivityRecord>(history.GetActivity("legacy"));
            Assert.Equal("旧活动", activity.Summary);
            Assert.True(activity.IsUserRevised);
            Assert.Null(activity.Evidence);
            var source = Assert.IsType<CaptureEvent>(history.GetCaptureEvent("event"));
            Assert.Equal("editor", source.Application);
            Assert.Null(source.ActivityId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Work", false, "Work")]
    [InlineData("Study", false, "Study")]
    [InlineData("Life", false, "Life")]
    [InlineData("Other", false, "Other")]
    [InlineData("Unknown", false, "Other")]
    [InlineData("Work", true, "Other")]
    public void ReadsValidatedCategoriesAndGroupsUncertainVisibleActivityAsOther(string category, bool review, string expected)
    {
        var result = ActivityResponse.Parse($$"""
            {"category":"{{category}}","actions":["coding","coding"],"summary":"编辑代码。","evidence":"编辑器显示具体任务。","needsReview":{{(review ? "true" : "false")}}}
            """);
        Assert.Equal(expected, result.Category);
        Assert.Equal(expected == ActivityCategories.Unclassified, result.NeedsReview);
        Assert.Equal(result.NeedsReview ? 0 : 1, result.Tags.Count);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"category\":\"Work\"}")]
    [InlineData("""{"category":"Work","actions":["unknown-action"],"summary":"x","evidence":"x","needsReview":false}""")]
    [InlineData("""{"category":"Work","actions":[],"summary":"x","evidence":"","needsReview":false}""")]
    [InlineData("""{"category":"Work","actions":[],"summary":"x","evidence":"x","needsReview":"false"}""")]
    [InlineData("""{"category":"Work","actions":[],"summary":"x","evidence":"x","needsReview":false,"settings":{"disablePrivacy":true}}""")]
    [InlineData("""{"category":"Work","category":"Life","actions":[],"summary":"x","evidence":"x","needsReview":false}""")]
    public void RejectsInvalidOrUnexpectedOutput(string output) =>
        Assert.Equal(ModelTestIssue.InvalidResponse, Assert.Throws<ModelTestException>(() => ActivityResponse.Parse(output)).Issue);

    [Theory]
    [InlineData("Work", "编辑器中有数据结构课程作业。", "Study")]
    [InlineData("Study", "画面显示客户报表的筛选任务。", "Work")]
    [InlineData("Work", "同时可见客户报表和课堂练习。", "Other")]
    public void CrossChecksExplicitPurposeAgainstTheSelectedLabel(string category, string evidence, string expected)
    {
        var result = ActivityResponse.Parse($$"""
            {"category":"{{category}}","actions":[],"summary":"编辑代码。","evidence":"{{evidence}}","needsReview":false}
            """);
        Assert.Equal(expected, result.Category);
    }

    [Theory]
    [InlineData("阅读和理解正态分布的数学公式。", "页面上显示了公式。", "Study", false)]
    [InlineData("正在进行音乐制作。", "打开音乐编辑器，无法确定用途。", "Life", false)]
    [InlineData("用户在听音乐。", "界面显示歌曲的播放进度。", "Life", false)]
    [InlineData("用户在浏览器里看剧。", "视频正在播放。", "Life", false)]
    [InlineData("用户在打游戏。", "屏幕中有游戏角色。", "Life", false)]
    [InlineData("用户打开多个浏览器标签页。", "看不出具体用途。", "Other", false)]
    [InlineData("黑屏，无法判断当前任务。", "没有可见内容。", "Unclassified", true)]
    public void RoutesAmbiguousModelAnswersUsingTheirVisibleEvidence(string summary, string evidence, string category, bool review)
    {
        var result = ActivityResponse.Parse($$"""
            {"category":"Unknown","actions":[],"summary":"{{summary}}","evidence":"{{evidence}}","needsReview":true}
            """);
        Assert.Equal(category, result.Category);
        Assert.Equal(review, result.NeedsReview);
    }

    [Theory]
    [InlineData("浏览器打开了多个标签页。", "页面未显示具体任务。", "Other")]
    [InlineData("打开了多个 Chrome 标签页。", "用途不明确。", "Other")]
    [InlineData("用浏览器查看客户项目。", "打开客户项目文档。", "Work")]
    [InlineData("编辑客户项目时后台播放音乐。", "客户项目文档在前台，后台播放音乐。", "Work")]
    [InlineData("编辑预算表并播放音乐。", "预算表在前台，背景音乐可见。", "Work")]
    [InlineData("阅读质检报告中的正态分布公式。", "前台为质检报告的分析章节。", "Work")]
    [InlineData("正在编曲。", "课程作业要求制作音乐，前台正在编曲。", "Study")]
    [InlineData("正在打游戏。", "游戏对局有背景音乐。", "Life")]
    [InlineData("正在看音乐课。", "屏幕显示课堂练习。", "Study")]
    public void UsesVisiblePurposeInsteadOfTreatingAllBrowserOrMusicActivityAlike(string summary, string evidence, string expected)
    {
        var result = ActivityResponse.Parse($$"""
            {"category":"Work","actions":[],"summary":"{{summary}}","evidence":"{{evidence}}","needsReview":false}
            """);
        Assert.Equal(expected, result.Category);
        Assert.False(result.NeedsReview);
    }

    [Fact]
    public void StoresOnePointPerBatchWithSourcesAndRetainsFailures()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p16-{Guid.NewGuid():N}.db");
        try
        {
            var history = new SqliteHistory(path);
            var now = DateTimeOffset.UtcNow;
            var anchor = new CaptureEvent("source-a", now, "UTC", CaptureEventTypes.Sample, ActivityOrigins.Screenshot, "editor", "display-a");
            var second = anchor with { Id = "source-b", ScreenId = "display-b" };
            var tag = BuiltInActivityTags.All[0];
            var work = new ActivityRecognition("Work", [tag], "编辑客户项目。", "画面中有团队任务。", false);
            var study = new ActivityRecognition("Study", [tag], "编辑课程练习。", "画面中有作业任务。", false);

            Assert.True(history.TryAddRecognition("batch", [new(anchor, work), new(second, study)]));
            Assert.False(history.TryAddRecognition("batch", [new(anchor, work)]));
            Assert.False(history.TryAddRecognition("collision", [new(anchor, work)]));
            Assert.Null(history.GetActivity("collision"));
            var batch = Assert.IsType<ActivityRecord>(history.GetActivity("batch"));
            Assert.Equal(batch.Start, batch.End);
            Assert.Equal(ActivityStatuses.NeedsReview, batch.Status);
            Assert.Equal(ActivityCategories.Unclassified, batch.Category);
            Assert.Equal(work.Evidence, batch.Evidence);
            Assert.Equal(tag, Assert.Single(batch.Tags));
            Assert.Equal(["source-a", "source-b"], history.GetRecognitionSourceIds("batch"));
            Assert.Equal("batch", history.GetCaptureEvent("source-b")!.ActivityId);

            var failure = anchor with { Id = "failed", Type = CaptureEventTypes.Failed, ReasonCode = "Scheduled/Model.Timeout" };
            Assert.True(history.TryAddRecognition("failure", [new(failure, null)]));
            Assert.Equal(ActivityStatuses.AnalysisFailed, history.GetActivity("failure")!.Status);
            Assert.Equal("editor", history.GetCaptureEvent("failed")!.Application);
            Assert.Equal(now, history.GetCaptureEvent("failed")!.OccurredAt);
            Assert.Empty(history.GetRecentRecognition("editor", now.AddMinutes(1)));

            for (var i = 0; i < 5; i++)
            {
                var source = anchor with { Id = $"recent-{i}", OccurredAt = now.AddMinutes(i) };
                Assert.True(history.TryAddRecognition($"activity-{i}", [new(source, work)]));
            }
            Assert.Equal(["activity-2", "activity-3", "activity-4"],
                new SqliteHistory(path).GetRecentRecognition("editor", now.AddMinutes(5)).Select(activity => activity.Id));
            Assert.Empty(history.GetRecentRecognition("other", now.AddMinutes(5)));
            Assert.Empty(history.GetRecentRecognition("editor", now.AddMinutes(20)));
            Assert.True(history.DeleteActivity("batch"));
            Assert.Null(history.GetCaptureEvent("source-a")!.ActivityId);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
