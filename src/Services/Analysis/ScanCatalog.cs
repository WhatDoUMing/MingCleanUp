using MingCleanUp.Core;

namespace MingCleanUp.Services;

public sealed record InventoryKind(string Subject, string Category, AdviceTier Limit, bool Directory);
public sealed record InventoryGroup(string Id, InventoryKind Kind, long Count, long Bytes, long Largest, long Older,
    long InProjects, long Numbered, long Aliases, long WithHigherVersion, long WithNewerPreview,
    IReadOnlyDictionary<string, long> Formats);
public sealed record InventoryRow(long Number, string Path, long Bytes, DateTime Modified, string Cohort,
    int Project, int Series, string Format, int Version, bool Alias, int Peers, bool HigherVersion, bool NewerPreview)
{
    public string Id => $"F{Number}";
    public bool CanReview { get; internal init; }
}

public sealed class ScanCatalog : IScanInventory, IDisposable
{
    readonly InventoryDatabase db = new();
    readonly object gate = new();
    readonly Dictionary<InventoryKind, int> kindIds = [];
    readonly Dictionary<int, InventoryKind> kinds = [];
    readonly Dictionary<string, int> projects = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> series = new(StringComparer.Ordinal);
    readonly HashSet<string> protectedFiles;
    readonly int idleDays;
    readonly DateTime now = DateTime.UtcNow;
    readonly Dictionary<string, InventoryRow> display = new(StringComparer.Ordinal);
    const string Fields = "id,path,bytes,mtime,kind,project,series,fmt,version,alias," +
        "coalesce(members-1,0),version>=0 AND highest>version,preview=1 AND mtime>0 AND latest>mtime,manual_id<>''";
    ScanReport? source;
    bool complete;
    public long Excluded { get; private set; }
    public long Files { get; private set; }
    public long Directories { get; private set; }
    public long Count => Files + Directories;
    public long Skipped { get; private set; }
    public int IdleDays => idleDays;
    public IReadOnlyList<InventoryGroup> Groups { get; private set; } = [];
    public IReadOnlyDictionary<string, InventoryRow> Display => display;

    public ScanCatalog(int idleDays, IEnumerable<string>? protectedFiles = null)
    {
        this.idleDays = idleDays;
        this.protectedFiles = (protectedFiles ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public void Exclude() => Excluded++;

    static int Intern(Dictionary<string, int> ids, string text)
    {
        if (text.Length == 0) return 0;
        if (!ids.TryGetValue(text, out var id)) ids[text] = id = ids.Count + 1;
        return id;
    }

    int KindId(InventoryKind kind)
    {
        if (!kindIds.TryGetValue(kind, out int id))
        {
            id = kindIds.Count + 1;
            kindIds[kind] = id;
            kinds[id] = kind;
        }
        return id;
    }

    static string OutsideRules(string path, string format, bool project)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Contains("副本", StringComparison.Ordinal) || name.EndsWith(" - Copy", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" (1)", StringComparison.Ordinal)) return "名称有副本线索，内容未经查重";
        if (name.Contains("预览", StringComparison.Ordinal) || name.Contains("preview", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("render", StringComparison.OrdinalIgnoreCase)) return "名称有预览或渲染线索";
        return format switch
        {
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "压缩包",
            ".exe" or ".dll" or ".pdb" or ".msi" or ".msix" => "程序及依赖",
            ".db" or ".sqlite" or ".vhd" or ".vhdx" or ".vmdk" or ".iso" => "数据库或镜像",
            ".doc" or ".docx" or ".ppt" or ".pptx" or ".xls" or ".xlsx" or ".pdf" or ".txt" or ".csv" => "文档或数据资料",
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".mp4" or ".mov" or ".mkv" or ".wav" or ".mp3" => "图像或音视频",
            ".py" or ".js" or ".cs" or ".ts" or ".md" or ".json" or ".psd" or ".blend" => "源码、配置或工程素材",
            ".tmp" or ".log" or ".cache" or ".pyc" => "可能的临时文件或日志",
            _ => project ? "工程内未分类文件" : "其他未分类文件"
        };
    }

    int Classify(Finding item, bool alias)
    {
        bool blocked = alias || AgentPlan.PrivateLocation(item);
        var limit = AgentPlan.Limit(item, null, blocked);
        var label = item.Category == Category.Residue && item.Label == "疑似残留" ?
            AgentPlan.FormatOf(item.Path) switch
            {
                ".bak" or ".old" => "来源待确认的备份或旧版",
                ".msi" or ".msix" or ".appinstaller" => "安装介质",
                ".part" or ".crdownload" or ".partial" or ".download" => "下载过程文件",
                _ => "疑似残留"
            } : AgentPlan.Kind(item);
        return KindId(new(label, item.Category.ToString(), limit, item.IsDirectory));
    }

    public void Observe(string path, long size, DateTime modified, string project, Finding? local, bool alias, bool restricted,
        bool installed = false, string manualFileId = "")
    {
        if (complete) throw new InvalidOperationException("扫描索引已完成");
        bool directory = local?.IsDirectory == true;
        if (protectedFiles.Contains(path) ||
            path.Contains(@"\.ssh\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\.gnupg\", StringComparison.OrdinalIgnoreCase))
        {
            if (!directory) Exclude();
            return;
        }
        if (directory) Directories++; else Files++;
        var format = directory ? "目录" : AgentPlan.FormatOf(path);
        var kind = installed && !directory ? KindId(new("软件本体文件", "Software", AdviceTier.Keep, false))
            : local == null
            ? KindId(new(OutsideRules(path, format, project.Length > 0), "Other",
                restricted || alias ? AdviceTier.Keep : AdviceTier.Review, false))
            : Classify(local, alias);
        int group = local?.NeedsKeeper == true ? Intern(series, local.Group) : 0;
        int version = local == null ? -1 : AgentPlan.Version(local) ?? -1;
        db.Add(path, size, modified.Ticks, kind, Intern(projects, project), group, format, version, alias, local?.IsPreview == true,
            local == null && !installed && !restricted && !alias && project.Length == 0 &&
            manualFileId.Length > 0 && !AgentPlan.PrivateLocation(path) ? manualFileId : "");
    }

    public void Complete(ScanReport report, CancellationToken token)
    {
        if (complete) throw new InvalidOperationException("扫描索引已完成");
        token.ThrowIfCancellationRequested();
        using var registration = token.Register(db.Interrupt);
        Skipped = report.Skipped;
        db.Run("CREATE TABLE final(path TEXT PRIMARY KEY,kind INTEGER,series INTEGER) WITHOUT ROWID");
        foreach (var item in report.Items)
        {
            token.ThrowIfCancellationRequested();
            db.Run("INSERT OR REPLACE INTO final VALUES(?,?,?)", item.Path, Classify(item, false),
                item.NeedsKeeper ? Intern(series, item.Group) : 0);
        }
        db.Run("UPDATE files SET manual_id='',kind=(SELECT kind FROM final WHERE final.path=files.path), " +
            "series=(SELECT series FROM final WHERE final.path=files.path) WHERE path IN (SELECT path FROM final) AND alias=0");
        db.Run("CREATE INDEX bySeries ON files(series) WHERE series>0");
        db.Run("CREATE TABLE related(series INTEGER PRIMARY KEY, members INTEGER, highest INTEGER, latest INTEGER)");
        db.Run("INSERT INTO related SELECT series,count(*),max(version),max(CASE WHEN preview=1 THEN mtime END) " +
            "FROM files WHERE series>0 GROUP BY series");
        db.Run("CREATE VIEW evidence AS SELECT * FROM files LEFT JOIN related USING(series)");
        foreach (var row in db.Select($"SELECT {Fields} FROM evidence WHERE path IN (SELECT path FROM final)", Read))
            display[row.Path] = row;
        db.Run("DROP TABLE final");
        db.Run("CREATE INDEX byKind ON files(kind)");
        db.Run("CREATE INDEX byProject ON files(project) WHERE project>0");
        var stats = db.Select("SELECT kind,fmt,count(*),total(CASE WHEN alias=0 THEN bytes ELSE 0 END),max(bytes)," +
            "sum(CASE WHEN mtime>0 AND mtime<=? THEN 1 ELSE 0 END),sum(project>0),sum(version>=0),sum(alias)," +
            "sum(version>=0 AND highest>version),sum(preview=1 AND mtime>0 AND latest>mtime) " +
            "FROM evidence GROUP BY kind,fmt ORDER BY kind,fmt",
            row => new { Kind = (int)row.Num(0), Format = row.Text(1), Count = row.Num(2), Bytes = row.Num(3),
                Largest = row.Num(4), Older = row.Num(5), Projects = row.Num(6), Numbered = row.Num(7),
                Aliases = row.Num(8), Higher = row.Num(9), Newer = row.Num(10) }, now.AddDays(-idleDays).Ticks);
        Groups = stats.GroupBy(s => s.Kind).Select(g => new InventoryGroup($"C{g.Key}", kinds[g.Key],
            g.Sum(s => s.Count), g.Sum(s => s.Bytes), g.Max(s => s.Largest), g.Sum(s => s.Older),
            g.Sum(s => s.Projects), g.Sum(s => s.Numbered), g.Sum(s => s.Aliases), g.Sum(s => s.Higher),
            g.Sum(s => s.Newer), g.ToDictionary(s => s.Format, s => s.Count))).ToArray();
        if (Groups.Sum(x => x.Count) != Count || Files + Excluded != report.Files + report.HardLinkAliases)
            throw new IOException("全量索引与扫描计数不一致，未启动分析。");
        token.ThrowIfCancellationRequested();
        db.Run("COMMIT");
        db.Run("PRAGMA query_only=ON");
        projects.Clear();
        series.Clear();
        source = report;
        complete = true;
    }

    static InventoryRow Read(InventoryDatabase.Row row) =>
        new(row.Num(0), row.Text(1), row.Num(2), new DateTime(row.Num(3), DateTimeKind.Utc),
            $"C{row.Num(4)}", (int)row.Num(5), (int)row.Num(6), row.Text(7), (int)row.Num(8), row.Num(9) != 0,
            (int)row.Num(10), row.Num(11) != 0, row.Num(12) != 0) { CanReview = row.Num(13) != 0 };

    public Finding ManualFile(ScanReport scan, InventoryRow row)
    {
        lock (gate)
        {
            if (!complete || scan != source || !row.CanReview || row != Get(row.Number))
                throw new InvalidOperationException("文件不属于本次可核对清单。");
            var id = db.Select("SELECT manual_id FROM files WHERE id=? AND manual_id<>''", r => r.Text(0), row.Number).Single();
            var file = new Finding
            {
                Path = row.Path, FileId = id, ModifiedUtc = row.Modified, Size = row.Bytes,
                Category = Category.Other, Eligibility = Eligibility.Manual, IsPersonal = true,
                Label = "手动选择的文件", Reason = "由你从全量清单中指定。请确认内容、用途及备份。"
            };
            scan.ManualFiles.Add(file);
            return file;
        }
    }

    public IReadOnlyList<InventoryRow> Page(string? cohort, long offset, int count, string search = "",
        int project = 0, int group = 0, string order = "id")
    {
        if (!complete) throw new InvalidOperationException("扫描尚未完成");
        if (offset < 0 || count is < 1 or > 200) throw new ArgumentOutOfRangeException();
        var clauses = new List<string>();
        var args = new List<object>();
        if (!string.IsNullOrEmpty(cohort))
        {
            if (!Groups.Any(g => g.Id == cohort)) throw new ArgumentException("没有该分组");
            clauses.Add("kind=?"); args.Add(int.Parse(cohort.AsSpan(1)));
        }
        if (project > 0) { clauses.Add("project=?"); args.Add(project); }
        if (group > 0) { clauses.Add("series=?"); args.Add(group); }
        if (search.Length != 0) { clauses.Add("instr(lower(path),lower(?))>0"); args.Add(search); }
        string where = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
        string sort = order switch
        {
            "largest" => "bytes DESC,id",
            "oldest" => "mtime,id",
            "id" => "id",
            _ => throw new ArgumentException("未知排序")
        };
        args.Add(count);
        args.Add(offset);
        lock (gate) return db.Select($"SELECT {Fields} FROM evidence{where} ORDER BY {sort} LIMIT ? OFFSET ?", Read, [.. args]);
    }

    internal IReadOnlyList<InventoryRow> After(long last)
    {
        if (!complete) throw new InvalidOperationException("扫描尚未完成");
        lock (gate) return db.Select($"SELECT {Fields} FROM evidence WHERE id>? ORDER BY id LIMIT 512", Read, last);
    }

    public InventoryRow? Get(long number)
    {
        lock (gate) return db.Select($"SELECT {Fields} FROM evidence WHERE id=?", Read, number).SingleOrDefault();
    }

    public void Dispose()
    {
        lock (gate) { source = null; db.Dispose(); }
    }
}
