using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

/// <summary>每个测试一个临时目录和数据库，结束后删除。</summary>
public sealed class TestDb : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "suizhai-tests", Guid.NewGuid().ToString("N"));
    public Database Db { get; }
    public ExcerptStore Excerpts { get; }
    public CategoryStore Categories { get; }

    /// <param name="schemaVersion">不为 null 时只建到这个旧版本的结构（测试升级），之后自己调用 Db.Initialize()。</param>
    public TestDb(int? schemaVersion = null)
    {
        Directory.CreateDirectory(Dir);
        Db = new Database(Path.Combine(Dir, "suizhai.db"));
        if (schemaVersion is { } v)
        {
            using var conn = Db.Open();
            Migrations.ApplyUpTo(conn, v);
        }
        else Db.Initialize();
        Excerpts = new ExcerptStore(Db);
        Categories = new CategoryStore(Db);
    }

    public long Add(string body, string note = "", long category = CategoryStore.InboxId, string tags = "", string title = "") =>
        Excerpts.Add(new ExcerptDraft
        {
            Body = body,
            Note = note,
            CategoryId = category,
            Tags = TextUtil.ParseTags(tags),
            Source = new ExcerptSource { App = "测试", Process = "test", Title = title },
        });

    public List<long> Search(string text, long? category = null) =>
        Excerpts.Query(new ExcerptFilter { Search = text, CategoryId = category }).Select(e => e.Id).ToList();

    public void Dispose()
    {
        Database.ReleaseFileHandles();
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}
