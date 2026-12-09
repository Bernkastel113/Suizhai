using Microsoft.Data.Sqlite;

namespace Suizhai.Core.Storage;

/// <summary>
/// 摘录写入、合并/拆分、回收站与 FTS 维护。
/// 查询、来源分组/别名和标签维护分别委托给 <see cref="Queries"/>、<see cref="Sources"/> 与 <see cref="Tags"/>，
/// 同时保留薄转发方法兼容既有调用方。
/// </summary>
public sealed class ExcerptStore(Database db)
{
    public SourceStore Sources { get; } = new(db);
    public TagStore Tags { get; } = new(db);
    public ExcerptQueryStore Queries { get; } = new(db);

    public long Add(ExcerptDraft draft)
    {
        // 截图摘录可以只有图片、没有文字
        if (string.IsNullOrWhiteSpace(draft.Body) && draft.Attachments.Count == 0) throw new InvalidOperationException("正文不能为空。");
        if (TextUtil.ExceedsLimit(draft.Body)) throw new InvalidOperationException("正文超过 1 MB 上限。");
        if (TextUtil.ExceedsLimit(draft.Translation)) throw new InvalidOperationException("译文超过 1 MB 上限。");

        var nowUtc = DateTime.UtcNow;
        var created = draft.CreatedAt is { } c ? c.ToUniversalTime() : nowUtc;
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var categoryId = EnsureCategory(conn, tx, draft.CategoryId);
        var id = Convert.ToInt64(conn.Scalar(tx, """
            INSERT INTO excerpts (body, note, category_id, source_app, source_process, source_title, source_url,
                                  capture_method, content_hash, created_at, updated_at)
            VALUES ($body, $note, $cat, $app, $proc, $title, $url, $method, $hash, $created, $created)
            RETURNING id
            """,
            ("$body", draft.Body), ("$note", draft.Note.Trim()), ("$cat", categoryId),
            ("$app", draft.Source.App), ("$proc", draft.Source.Process), ("$title", draft.Source.Title),
            ("$url", draft.Source.Url.Trim()), ("$method", draft.Source.CaptureMethod),
            ("$hash", TextUtil.ContentHash(draft.Body)), ("$created", Database.ToDb(created))));
        // 星标、颜色只在需要时写（升级测试会在旧结构上调用 Add）
        if (draft.Starred) conn.Execute(tx, "UPDATE excerpts SET starred_at = $t WHERE id = $id", ("$t", Database.ToDb(nowUtc)), ("$id", id));
        if (draft.ColorLabel is >= 1 and <= ColorLabels.Count)
            conn.Execute(tx, "UPDATE excerpts SET color_label = $c WHERE id = $id", ("$c", draft.ColorLabel), ("$id", id));
        if (!string.IsNullOrWhiteSpace(draft.Translation))
            conn.Execute(tx, "UPDATE excerpts SET translation = $text WHERE id = $id", ("$text", draft.Translation.Trim()), ("$id", id));
        if (draft.Tags.Count > 0) TagStore.SetTags(conn, tx, id, draft.Tags, cleanupUnused: false);
        foreach (var file in draft.Attachments) AttachmentStore.Insert(conn, tx, id, file, nowUtc);
        RefreshFts(db, conn, tx, id);
        tx.Commit();
        return id;
    }

    public void Update(long id, string body, string note, long categoryId, IReadOnlyList<string> tags, string sourceUrl, string? translation = null)
    {
        if (TextUtil.ExceedsLimit(body)) throw new InvalidOperationException("正文超过 1 MB 上限。");
        if (translation is not null && TextUtil.ExceedsLimit(translation)) throw new InvalidOperationException("译文超过 1 MB 上限。");

        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        if (string.IsNullOrWhiteSpace(body) && conn.Scalar(tx, "SELECT 1 FROM attachments WHERE excerpt_id = $id LIMIT 1", ("$id", id)) is null)
            throw new InvalidOperationException("正文不能为空。");
        categoryId = EnsureCategory(conn, tx, categoryId);
        var changed = translation is null
            ? conn.Execute(tx, """
                UPDATE excerpts SET body = $body, note = $note, category_id = $cat, source_url = $url,
                                    content_hash = $hash, updated_at = $now
                WHERE id = $id
                """,
                ("$body", body), ("$note", note.Trim()), ("$cat", categoryId), ("$url", sourceUrl.Trim()),
                ("$hash", TextUtil.ContentHash(body)), ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id))
            : conn.Execute(tx, """
                UPDATE excerpts SET body = $body, translation = $translation, note = $note, category_id = $cat, source_url = $url,
                                    content_hash = $hash, updated_at = $now
                WHERE id = $id
                """,
                ("$body", body), ("$translation", translation.Trim()), ("$note", note.Trim()), ("$cat", categoryId), ("$url", sourceUrl.Trim()),
                ("$hash", TextUtil.ContentHash(body)), ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id));
        if (changed == 0) throw new InvalidOperationException("这条摘录已不存在。");
        TagStore.SetTags(conn, tx, id, tags);
        RefreshFts(db, conn, tx, id);
        tx.Commit();
    }

    public bool TryAddTranslation(long id, string original, string translation)
    {
        if (string.IsNullOrWhiteSpace(translation) || TextUtil.ExceedsLimit(translation))
            throw new InvalidOperationException("译文不能为空或超过 1 MB。");

        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var changed = conn.Execute(tx, """
            UPDATE excerpts SET translation = $translation, updated_at = $now
            WHERE id = $id AND deleted_at IS NULL AND content_hash = $hash AND translation = ''
            """, ("$translation", translation.Trim()), ("$now", Database.ToDb(DateTime.UtcNow)),
            ("$id", id), ("$hash", TextUtil.ContentHash(original)));
        if (changed == 0) return false;
        RefreshFts(db, conn, tx, id);
        tx.Commit();
        return true;
    }

    /// <summary>
    /// 把一段文字接在已有摘录的正文后面（空一行分隔），用于连续摘录同一篇文章的几段。
    /// 已经包含这段文字时不重复追加。
    /// </summary>
    public AppendResult AppendBody(long id, string text)
    {
        text = TextUtil.NormalizeNewlines(text).Trim();
        if (text.Length == 0) throw new InvalidOperationException("追加的内容是空的。");

        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        using var cmd = conn.Command("""
            SELECT e.body, c.name FROM excerpts e JOIN categories c ON c.id = e.category_id
            WHERE e.id = $id AND e.deleted_at IS NULL
            """, tx, ("$id", id));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new AppendResult(AppendOutcome.Missing);
        var (body, category) = (r.GetString(0), r.GetString(1));
        r.Close();

        if (TextUtil.NormalizeNewlines(body).Contains(text, StringComparison.Ordinal))
            return new AppendResult(AppendOutcome.AlreadyContained, category);
        var newline = body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var trimmedBody = body.TrimEnd();
        var combined = trimmedBody.Length == 0
            ? text.Replace("\n", newline)
            : trimmedBody + newline + newline + text.Replace("\n", newline);
        if (TextUtil.ExceedsLimit(combined)) return new AppendResult(AppendOutcome.TooLong, category);

        conn.Execute(tx, "UPDATE excerpts SET body = $body, content_hash = $hash, updated_at = $now WHERE id = $id",
            ("$body", combined), ("$hash", TextUtil.ContentHash(combined)), ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id));
        RefreshFts(db, conn, tx, id);
        tx.Commit();
        return new AppendResult(AppendOutcome.Appended, category);
    }

    public void Move(long id, long categoryId)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        categoryId = EnsureCategory(conn, tx, categoryId);
        conn.Execute(tx, "UPDATE excerpts SET category_id = $cat, updated_at = $now WHERE id = $id",
            ("$cat", categoryId), ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id));
        tx.Commit();
    }

    // ---------- 星标（不算修改内容，不更新修改时间） ----------

    public void SetStarred(long id, bool starred) => SetStarredMany([id], starred);

    public int SetStarredMany(IReadOnlyCollection<long> ids, bool starred)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        var n = ids.Sum(id => starred
            ? conn.Execute(tx, "UPDATE excerpts SET starred_at = $now WHERE id = $id AND starred_at IS NULL", ("$now", now), ("$id", id))
            : conn.Execute(tx, "UPDATE excerpts SET starred_at = NULL WHERE id = $id AND starred_at IS NOT NULL", ("$id", id)));
        tx.Commit();
        return n;
    }

    public int StarredCount()
    {
        using var conn = db.Open();
        return Convert.ToInt32(conn.Scalar("SELECT COUNT(*) FROM excerpts WHERE starred_at IS NOT NULL AND deleted_at IS NULL"));
    }

    // ---------- 颜色标签（和星标一样，不算修改内容） ----------

    public int SetColorMany(IReadOnlyCollection<long> ids, int? label)
    {
        if (label is { } l && l is < 1 or > ColorLabels.Count) throw new ArgumentOutOfRangeException(nameof(label));
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = ids.Sum(id => conn.Execute(tx, "UPDATE excerpts SET color_label = $c WHERE id = $id AND color_label IS NOT $c",
            ("$c", label), ("$id", id)));
        tx.Commit();
        return n;
    }

    public void RestoreColors(IReadOnlyDictionary<long, int?> colors)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        foreach (var (id, color) in colors) conn.Execute(tx, "UPDATE excerpts SET color_label = $c WHERE id = $id", ("$c", color), ("$id", id));
        tx.Commit();
    }

    // ---------- 合并为一条、拆成新摘录 ----------

    public MergeUndo Merge(IReadOnlyCollection<long> ids)
    {
        var items = ids.Distinct().Select(Get).OfType<Excerpt>().Where(e => e.DeletedAt is null)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToList();
        if (items.Count < 2) throw new InvalidOperationException("至少要选两条才能合并。");
        var kept = items[0];
        var newline = kept.Body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var body = string.Join(newline + newline, items.Select(e => e.Body.Trim()).Where(b => b.Length > 0));
        if (TextUtil.ExceedsLimit(body)) throw new InvalidOperationException("合并后的正文超过 1 MB 上限。");
        var note = string.Join(newline, items.Select(e => e.Note.Trim()).Where(n => n.Length > 0));
        var translation = string.Join(newline + newline, items.Select(e => e.Translation).Where(s => s.Length > 0));
        if (TextUtil.ExceedsLimit(translation)) throw new InvalidOperationException("合并后的译文超过 1 MB 上限。");
        var tags = items.SelectMany(e => e.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var starred = items.Select(e => e.StarredAt).FirstOrDefault(s => s is not null);
        var color = items.Select(e => e.ColorLabel).FirstOrDefault(c => c is not null);
        var others = items.Skip(1).Select(e => e.Id).ToList();

        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        conn.Execute(tx, """
            UPDATE excerpts SET body = $body, note = $note, translation = $translation, content_hash = $hash,
                                updated_at = $now, starred_at = $star, color_label = $color
            WHERE id = $id AND deleted_at IS NULL
            """, ("$body", body), ("$note", note), ("$hash", TextUtil.ContentHash(body)), ("$now", now),
            ("$star", starred is { } s ? Database.ToDb(s) : null), ("$color", color), ("$id", kept.Id), ("$translation", translation));
        TagStore.SetTags(conn, tx, kept.Id, tags);
        RefreshFts(db, conn, tx, kept.Id);
        var moved = new List<(long, long)>();
        var schemaVersion = db.GetSchemaVersion(conn, tx);
        var otherSet = others.ToHashSet();
        foreach (var id in others)
        {
            using (var cmd = conn.Command("SELECT id FROM attachments WHERE excerpt_id = $id", tx, ("$id", id)))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) moved.Add((r.GetInt64(0), id));
            conn.Execute(tx, "UPDATE attachments SET excerpt_id = $kept WHERE excerpt_id = $id", ("$kept", kept.Id), ("$id", id));
            // 迁移回顾计划（保留项尚未加入回顾时沿用被合并项的计划）
            conn.Execute(tx, """
                INSERT OR IGNORE INTO review_items (excerpt_id, due_date, interval_days, reviews, last_reviewed_at)
                SELECT $kept, due_date, interval_days, reviews, last_reviewed_at FROM review_items WHERE excerpt_id = $id
                """, ("$kept", kept.Id), ("$id", id));
            // 迁移手动关联到保留项（忽略自关联及与待合并项之间的内部关联）
            var linkedTargets = new List<long>();
            using (var cmd = conn.Command("SELECT CASE WHEN from_id = $id THEN to_id ELSE from_id END FROM excerpt_links WHERE from_id = $id OR to_id = $id", tx, ("$id", id)))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) linkedTargets.Add(r.GetInt64(0));
            foreach (var target in linkedTargets)
            {
                if (target == kept.Id || otherSet.Contains(target)) continue;
                var (lo, hi) = kept.Id < target ? (kept.Id, target) : (target, kept.Id);
                if (conn.Scalar(tx, "SELECT 1 FROM excerpt_links WHERE (from_id = $a AND to_id = $b) OR (from_id = $b AND to_id = $a)",
                        ("$a", lo), ("$b", hi)) is null)
                {
                    conn.Execute(tx, "INSERT OR IGNORE INTO excerpt_links (from_id, to_id, created_at) VALUES ($a, $b, $now)",
                        ("$a", lo), ("$b", hi), ("$now", now));
                }
            }
            // 迁移所在素材清单（保留项尚未在该清单时顺延接入）
            if (schemaVersion >= 6)
            {
                conn.Execute(tx, """
                    INSERT OR IGNORE INTO material_list_entries (list_id, excerpt_id, position)
                    SELECT m.list_id, $kept, (SELECT COALESCE(MAX(m2.position), 0) + 1 FROM material_list_entries m2 WHERE m2.list_id = m.list_id)
                    FROM material_list_entries m WHERE m.excerpt_id = $id
                    """, ("$kept", kept.Id), ("$id", id));
            }
            conn.Execute(tx, "UPDATE excerpts SET deleted_at = $now WHERE id = $id", ("$now", now), ("$id", id));
        }
        tx.Commit();
        return new MergeUndo(kept.Id, kept.Body, kept.Note, kept.Tags, kept.StarredAt, kept.ColorLabel, others, moved, kept.Translation);
    }

    public void UndoMerge(MergeUndo undo)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, """
            UPDATE excerpts SET body = $body, note = $note, translation = $translation,
                                content_hash = $hash, starred_at = $star, color_label = $color WHERE id = $id
            """, ("$body", undo.Body), ("$note", undo.Note), ("$hash", TextUtil.ContentHash(undo.Body)),
            ("$star", undo.StarredAt is { } s ? Database.ToDb(s) : null), ("$color", undo.ColorLabel), ("$id", undo.KeptId),
            ("$translation", undo.Translation));
        TagStore.SetTags(conn, tx, undo.KeptId, undo.Tags);
        RefreshFts(db, conn, tx, undo.KeptId);
        foreach (var id in undo.Trashed) conn.Execute(tx, "UPDATE excerpts SET deleted_at = NULL WHERE id = $id", ("$id", id));
        foreach (var (attachment, owner) in undo.MovedImages ?? [])
            conn.Execute(tx, "UPDATE attachments SET excerpt_id = $owner WHERE id = $a AND EXISTS (SELECT 1 FROM excerpts WHERE id = $owner)",
                ("$owner", owner), ("$a", attachment));
        tx.Commit();
    }

    public long SplitOff(long id, int start, int length)
    {
        var e = Get(id) ?? throw new InvalidOperationException("这条摘录已不存在。");
        if (start < 0 || length <= 0 || start + length > e.Body.Length) throw new InvalidOperationException("选中的范围不对，请重新选择。");
        return SplitOff(id, CollapseBlankLines(e.Body.Remove(start, length)), e.Body.Substring(start, length));
    }

    public long SplitOff(long id, string remaining, string piece)
    {
        var e = Get(id) ?? throw new InvalidOperationException("这条摘录已不存在。");
        piece = piece.Trim();
        var rest = remaining.Trim();
        if (piece.Length == 0) throw new InvalidOperationException("选中的是空白，没有可以拆出来的文字。");
        if (rest.Length == 0) throw new InvalidOperationException("不能把整条正文都拆出去。");
        if (TextUtil.ExceedsLimit(piece) || TextUtil.ExceedsLimit(rest)) throw new InvalidOperationException("正文超过 1 MB 上限。");

        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        var updated = conn.Execute(tx, "UPDATE excerpts SET body = $body, content_hash = $hash, updated_at = $now WHERE id = $id AND deleted_at IS NULL",
            ("$body", rest), ("$hash", TextUtil.ContentHash(rest)), ("$now", now), ("$id", id));
        if (updated == 0) throw new InvalidOperationException("这条摘录已不存在。");
        RefreshFts(db, conn, tx, id);
        var newIdObj = conn.Scalar(tx, """
            INSERT INTO excerpts (body, note, category_id, source_app, source_process, source_title, source_url, capture_method,
                                  content_hash, created_at, updated_at, color_label)
            SELECT $body, '', category_id, source_app, source_process, source_title, source_url, 'split', $hash, $created, $now, color_label
            FROM excerpts WHERE id = $id AND deleted_at IS NULL
            RETURNING id
            """, ("$body", piece), ("$hash", TextUtil.ContentHash(piece)), ("$created", Database.ToDb(e.CreatedAt.AddMilliseconds(1))),
            ("$now", now), ("$id", id));
        if (newIdObj is null or DBNull) throw new InvalidOperationException("这条摘录已不存在。");
        var newId = Convert.ToInt64(newIdObj);
        if (e.Tags.Count > 0) TagStore.SetTags(conn, tx, newId, e.Tags, cleanupUnused: false);
        RefreshFts(db, conn, tx, newId);
        tx.Commit();
        return newId;
    }

    public void UndoSplit(long id, string oldBody, long newId)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, "UPDATE excerpts SET body = $body, content_hash = $hash WHERE id = $id",
            ("$body", oldBody), ("$hash", TextUtil.ContentHash(oldBody)), ("$id", id));
        RefreshFts(db, conn, tx, id);
        conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid = $id", ("$id", newId));
        conn.Execute(tx, "DELETE FROM excerpts WHERE id = $id", ("$id", newId));
        TagStore.DeleteUnusedTags(conn, tx);
        tx.Commit();
    }

    static string CollapseBlankLines(string text)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = TextUtil.NormalizeNewlines(text).Split('\n');
        var result = new List<string>();
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0 && result.Count > 0 && result[^1].Trim().Length == 0) continue;
            result.Add(line.TrimEnd());
        }
        return string.Join(newline, result);
    }

    // ---------- 回收站与批量写操作 ----------

    public int PurgeTrashOlderThan(DateTime cutoffUtc)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var cutoff = Database.ToDb(cutoffUtc);
        conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid IN (SELECT id FROM excerpts WHERE deleted_at IS NOT NULL AND deleted_at < $c)", ("$c", cutoff));
        var n = conn.Execute(tx, "DELETE FROM excerpts WHERE deleted_at IS NOT NULL AND deleted_at < $c", ("$c", cutoff));
        TagStore.DeleteUnusedTags(conn, tx);
        tx.Commit();
        return n;
    }

    public void MoveToTrash(long id)
    {
        using var conn = db.Open();
        conn.Execute("UPDATE excerpts SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL",
            ("$now", Database.ToDb(DateTime.UtcNow)), ("$id", id));
    }

    public void Restore(long id)
    {
        using var conn = db.Open();
        conn.Execute("UPDATE excerpts SET deleted_at = NULL WHERE id = $id", ("$id", id));
    }

    public void DeletePermanently(long id)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        if (conn.Execute(tx, "DELETE FROM excerpts WHERE id = $id AND deleted_at IS NOT NULL", ("$id", id)) == 0) return;
        conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid = $id", ("$id", id));
        TagStore.DeleteUnusedTags(conn, tx);
        tx.Commit();
    }

    public int EmptyTrash()
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid IN (SELECT id FROM excerpts WHERE deleted_at IS NOT NULL)");
        var n = conn.Execute(tx, "DELETE FROM excerpts WHERE deleted_at IS NOT NULL");
        TagStore.DeleteUnusedTags(conn, tx);
        tx.Commit();
        return n;
    }

    public int ReplaceBodies(IReadOnlyList<(long Id, string Expected, string Body)> changes)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = 0;
        foreach (var (id, expected, body) in changes)
        {
            if (conn.Execute(tx, "UPDATE excerpts SET body = $body, content_hash = $hash WHERE id = $id AND body = $old",
                    ("$body", body), ("$hash", TextUtil.ContentHash(body)), ("$id", id), ("$old", expected)) == 0) continue;
            RefreshFts(db, conn, tx, id);
            n++;
        }
        tx.Commit();
        return n;
    }

    public int MoveMany(IReadOnlyCollection<long> ids, long categoryId)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        categoryId = EnsureCategory(conn, tx, categoryId);
        var now = Database.ToDb(DateTime.UtcNow);
        var n = ids.Sum(id => conn.Execute(tx, "UPDATE excerpts SET category_id = $cat, updated_at = $now WHERE id = $id AND deleted_at IS NULL",
            ("$cat", categoryId), ("$now", now), ("$id", id)));
        tx.Commit();
        return n;
    }

    public int MoveToTrashMany(IReadOnlyCollection<long> ids)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var now = Database.ToDb(DateTime.UtcNow);
        var n = ids.Sum(id => conn.Execute(tx, "UPDATE excerpts SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL",
            ("$now", now), ("$id", id)));
        tx.Commit();
        return n;
    }

    public int RestoreMany(IReadOnlyCollection<long> ids)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = ids.Sum(id => conn.Execute(tx, "UPDATE excerpts SET deleted_at = NULL WHERE id = $id AND deleted_at IS NOT NULL", ("$id", id)));
        tx.Commit();
        return n;
    }

    public int DeletePermanentlyMany(IReadOnlyCollection<long> ids)
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        var n = 0;
        foreach (var id in ids)
        {
            if (conn.Execute(tx, "DELETE FROM excerpts WHERE id = $id AND deleted_at IS NOT NULL", ("$id", id)) == 0) continue;
            conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid = $id", ("$id", id));
            n++;
        }
        TagStore.DeleteUnusedTags(conn, tx);
        tx.Commit();
        return n;
    }

    /// <summary>重建全文检索索引（用于修复异常失同步）。</summary>
    public void RebuildFts()
    {
        using var conn = db.Open();
        using var tx = conn.BeginImmediateTransaction();
        conn.Execute(tx, "DELETE FROM excerpt_fts");
        var indexedNote = db.GetSchemaVersion(conn, tx) >= 5 ? "e.note || char(10) || e.translation" : "e.note";
        conn.Execute(tx, $"""
            INSERT INTO excerpt_fts (rowid, body, note, tags, source_title)
            SELECT e.id, e.body, {indexedNote},
                   IFNULL((SELECT group_concat(t.name, ' ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id), ''),
                   e.source_title
            FROM excerpts e
            """);
        tx.Commit();
    }

    // ---------- 委托转发（保持既有 API 兼容） ----------

    public Excerpt? Get(long id) => Queries.Get(id);
    public DuplicateInfo? FindDuplicate(string body, long? excludeId = null) => Queries.FindDuplicate(body, excludeId);
    public IReadOnlyList<ExcerptSummary> Query(ExcerptFilter filter) => Queries.Query(filter);
    public int Count(ExcerptFilter filter) => Queries.Count(filter);
    public int BilingualCount() => Queries.BilingualCount();
    public ExcerptSummary? Summary(long id) => Queries.Summary(id);
    public IReadOnlyList<Excerpt> QueryFull(ExcerptFilter filter) => Queries.QueryFull(filter);
    public IReadOnlyList<(string SourceKey, Excerpt Excerpt)> AllWithSourceKeys() => Queries.AllWithSourceKeys();
    public List<(long Id, string Body)> AllBodies() => Queries.AllBodies();
    public IReadOnlyDictionary<DateTime, int> DailyCounts(DateTime sinceUtc) => Queries.DailyCounts(sinceUtc);
    public int CountSince(DateTime sinceUtc) => Queries.CountSince(sinceUtc);
    public IReadOnlyList<(long Id, DateTime CreatedAt)> AllDates() => Queries.AllDates();

    public IReadOnlyList<TagCount> TagCounts() => Tags.TagCounts();
    public IReadOnlyList<string> AllTags() => Tags.AllTags();
    public int AddTagsMany(IReadOnlyCollection<long> ids, IReadOnlyList<string> tags) => Tags.AddTagsMany(ids, tags);
    public int RemoveTagsMany(IReadOnlyDictionary<long, IReadOnlyList<string>> removals) => Tags.RemoveTagsMany(removals);

    public IReadOnlyList<SourceGroup> SourceGroupsSince(DateTime sinceUtc, int limit) => Sources.SourceGroupsSince(sinceUtc, limit);
    public IReadOnlyList<SourceGroup> SourceGroups(int minCount = 2, int? limit = null) => Sources.SourceGroups(minCount, limit);
    public SourceGroup? SourceGroupOf(long id) => Sources.SourceGroupOf(id);
    public SourceGroup? SourceGroupByKey(string key) => Sources.SourceGroupByKey(key);
    public void RenameSource(string key, string? title) => Sources.RenameSource(key, title);
    public void MergeSource(string fromKey, string intoKey) => Sources.MergeSource(fromKey, intoKey);
    public int SplitSource(string key) => Sources.SplitSource(key);
    public IReadOnlyDictionary<string, string> SourceTitleOverrides() => Sources.SourceTitleOverrides();

    static long EnsureCategory(SqliteConnection conn, SqliteTransaction tx, long categoryId) =>
        conn.Scalar(tx, "SELECT id FROM categories WHERE id = $id", ("$id", categoryId)) is null ? CategoryStore.InboxId : categoryId;

    internal static void RefreshFts(Database db, SqliteConnection conn, SqliteTransaction tx, long id)
    {
        conn.Execute(tx, "DELETE FROM excerpt_fts WHERE rowid = $id", ("$id", id));
        var indexedNote = db.GetSchemaVersion(conn, tx) >= 5 ? "e.note || char(10) || e.translation" : "e.note";
        conn.Execute(tx, $"""
            INSERT INTO excerpt_fts (rowid, body, note, tags, source_title)
            SELECT e.id, e.body, {indexedNote},
                   IFNULL((SELECT group_concat(t.name, ' ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id), ''),
                   e.source_title
            FROM excerpts e WHERE e.id = $id
            """, ("$id", id));
    }
}
