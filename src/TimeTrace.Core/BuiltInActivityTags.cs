namespace TimeTrace.Core;

public static class BuiltInActivityTags
{
    public static IReadOnlyList<ActivityTag> All { get; } = Array.AsReadOnly<ActivityTag>(
    [
        new("coding", "写代码", true),
        new("writing-docs", "写文档", true),
        new("meeting", "开会", true),
        new("communication", "沟通", true),
        new("research", "查资料", true),
        new("online-course", "看网课", true),
        new("reading-docs", "读文档", true),
        new("note-taking", "做笔记", true),
        new("practice", "做练习／刷题", true),
        new("watching-videos", "刷视频", true),
        new("gaming", "打游戏", true),
        new("reading-fiction", "看小说", true),
        new("shopping", "网购", true),
        new("taking-a-break", "主动休息", true)
    ]);
}
