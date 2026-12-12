using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using System.IO;
using System.Text.Json;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ReportGenerationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly ActivityTag Practice = BuiltInActivityTags.All.Single(tag => tag.Id == "practice");

    [Fact]
    public void CustomTemplateSnapshotSurvivesCatalogChanges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timetrace-templates-{Guid.NewGuid():N}.json");
        try
        {
            var template = new CustomReportTemplate(Guid.NewGuid(), "课程练习复盘", ReportTemplate.Study, "优先呈现课程练习");
            var catalog = new ReportTemplateFile(path);
            Assert.Empty(catalog.Read());
            catalog.Save([template]);
            var loaded = Assert.Single(new ReportTemplateFile(path).Read());
            Assert.Equal(template, loaded);
            var selection = new ReportSelection(ReportPeriod.Day, null, null, null, false) { CustomTemplate = loaded };
            var reportJson = JsonSerializer.Serialize(selection);
            catalog.Save([loaded with { Name = "新名称", BaseTemplate = ReportTemplate.Work }]);
            catalog.Save([]);

            var snapshot = JsonSerializer.Deserialize<ReportSelection>(reportJson)!.CustomTemplate!;
            Assert.Empty(catalog.Read());
            Assert.Equal(template, snapshot);
            var body = new ReportDraft(Preview(), snapshot.BaseTemplate, TimeZoneInfo.Utc, snapshot.Name).Render();
            Assert.StartsWith(snapshot.Name, body);
            Assert.Contains("观察到的练习", body);
            Assert.Contains("[依据 3]", body);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LocalReportsKeepDeduplicatedFactsAndStableSourceNumbers()
    {
        var preview = Preview();
        var work = new ReportDraft(preview, ReportTemplate.Work, TimeZoneInfo.Utc).Render();
        Assert.Contains("观察到的工作事项", work);
        Assert.Contains("修订文档  [依据 1、2]", work);
        Assert.Contains("待确认记录", work);
        Assert.DoesNotContain("已完成", work);

        var study = new ReportDraft(preview, ReportTemplate.Study, TimeZoneInfo.Utc).Render();
        Assert.Contains("观察到的练习", study);
        Assert.Contains("练习正态分布（做练习／刷题）  [依据 3]", study);

        var time = new ReportDraft(preview, ReportTemplate.TimeDistribution, TimeZoneInfo.Utc).Render();
        Assert.Contains("纳入活动 0 小时 30 分 0 秒", time);
        Assert.Contains("未观察 0 小时 20 分 0 秒", time);
        Assert.Contains("做练习／刷题  0 小时 10 分 0 秒", time);
        Assert.Contains("2026-12-07 · 修订文档", time);
    }

    [Theory]
    [InlineData("[[2],[1],[3]]", true)]
    [InlineData("[[3],[1],[1]]", false)]
    [InlineData("[[2],[1],[9]]", false)]
    [InlineData("[[2],[1]]", true)]
    [InlineData("[[2,1]]", true)]
    [InlineData("[]", false)]
    [InlineData("[[1],[2],[3],[]]", false)]
    [InlineData("已交付文档", false)]
    public void ModelCanOrderTopicsButMustUseOnlyTheFixedSources(string reply, bool valid)
    {
        var draft = new ReportDraft(Preview(), ReportTemplate.Work, TimeZoneInfo.Utc);
        if (!valid)
        {
            var error = Assert.Throws<ModelTestException>(() => ReportOrganization.Parse(reply, draft.Topics));
            Assert.Equal(ModelTestIssue.InvalidResponse, error.Issue);
            return;
        }

        var text = draft.Render(ReportOrganization.Parse(reply, draft.Topics));
        Assert.True(text.IndexOf("[依据 3]", StringComparison.Ordinal) < text.IndexOf("[依据 1、2]", StringComparison.Ordinal));
        Assert.Contains("[依据 4]", text);
        Assert.DoesNotContain("[依据 1、2、3]", text);
    }

    [Fact]
    public void LongReportsCollapseIdenticalTopicsAndCheckModelGroupings()
    {
        var range = new ReportRange(Start, Start.AddDays(3));
        ActivityRecord[] activities =
        [
            Record("a", 0, ActivityCategories.Work, "查看部署文档修订"),
            Record("b", 5, ActivityCategories.Work, "记录客户发票的核对问题"),
            Record("c", 1440, ActivityCategories.Work, "查看部署文档修订"),
            Record("d", 1460, ActivityCategories.Work, "核对部署文档中的回滚步骤"),
            Record("e", 1480, ActivityCategories.Work, "人工补录：已提交回滚说明") with { Origin = ActivityOrigins.Manual }
        ];
        var preview = ReportPreview.Create(range, activities, [], null, null, true);
        var draft = new ReportDraft(preview, ReportTemplate.TimeDistribution, TimeZoneInfo.Utc);
        var deployment = draft.Topics[0];
        Assert.Equal([1, 3], deployment.Sources);
        Assert.Equal([new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8)], deployment.Days);

        var organization = ReportOrganization.Parse("[[1,2,3],[4]]", draft.Topics);
        Assert.Equal([1, 3], organization[0].Select(topic => topic.Number));
        Assert.Equal(2, Assert.Single(organization[1]).Number);
        var body = draft.Render(organization);
        Assert.Contains("2026-12-07、2026-12-08 · 查看部署文档修订；核对部署文档中的回滚步骤  [依据 1、3、4]", body);
        Assert.Contains("记录客户发票的核对问题  [依据 2]", body);
        Assert.Contains("〔含人工记录〕人工补录：已提交回滚说明  [依据 5]", body);
    }

    private static ReportPreview Preview()
    {
        var range = new ReportRange(Start, Start.AddHours(1));
        ActivityRecord[] activities =
        [
            Record("a", 0, ActivityCategories.Work, "修订文档"),
            Record("b", 10, ActivityCategories.Work, "修订文档"),
            Record("c", 20, ActivityCategories.Study, "练习正态分布", [Practice]),
            Record("d", 30, ActivityCategories.Unclassified, "内容待核对")
        ];
        var slices = TimelineStatistics.Project(range.Start, range.End, [], [], activities, mergeActivities: false);
        return ReportPreview.Create(range, activities, slices, null, null, includePending: true);
    }

    private static ActivityRecord Record(string id, int minute, string category, string summary,
        ActivityTag[]? tags = null) => new(id, Start.AddMinutes(minute), Start.AddMinutes(minute + 10),
        "UTC", ActivityOrigins.Screenshot, category, summary,
        category == ActivityCategories.Unclassified ? ActivityStatuses.NeedsReview : ActivityStatuses.Completed, tags ?? []);
}
