using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Audit
{
    /// <summary>
    /// 值审计（<c>db.Aop.AuditValue</c>）—— <b>真库</b>验证。
    /// <para>
    /// Core 层用的是假连接，只能证明「事件响了、参数清单变了」。这一层要证明的是
    /// <b>值真的写进了库</b>——所以每条用例都<b>回读</b>，绝不信影响行数或事件字段：
    /// <list type="number">
    /// <item>改写后的值到了库里（不是"事件里改了、SQL 里还是原值"）；</item>
    /// <item><b>实体批量逐行不同的值各自落库</b>（若「整块同值」判断用审计前的值，
    /// 语句会合并成一条常量 SET，第 2..N 行拿到第 1 行的值 —— 这种错只有回读才看得见）；</item>
    /// <item>UPSERT 的 <c>Kind</c> 是 <c>Upsert</c>，且改写对冲突分支同样生效。</item>
    /// </list>
    /// </para>
    /// <para>表名带 <c>smoke</c> 前缀是硬要求（库指纹用例靠它排除瞬态表）。</para>
    /// </summary>
    public class AuditRealDbTests
    {
        private const string TableName = "smoke_audit";

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（删表在 finally）。</summary>
        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.Ado.ExecuteSql("INSERT INTO " + Ref(engine)
                        + " (" + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                        + ", " + Col(engine, "updated_by") + ", " + Col(engine, "updated_at") + ")"
                        + " VALUES (1, 'one', 1, NULL, NULL)");
                    db.Ado.ExecuteSql("INSERT INTO " + Ref(engine)
                        + " (" + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                        + ", " + Col(engine, "updated_by") + ", " + Col(engine, "updated_at") + ")"
                        + " VALUES (2, 'two', 2, NULL, NULL)");

                    Assert.Equal(2L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        // ─────────────────────────── INSERT ───────────────────────────

        /// <summary>
        /// <b>插入时打审计标记 → 库里必须真是那个值</b>（不是只改了事件参数）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_审计改写真的落库(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Kind == AopAuditKind.Insert && e.Column.PropertyName == "UpdatedBy")
                    {
                        e.NewValue = "audit-insert";
                    }
                };

                int affected = db.InsertInto<SmokeAuditRow>()
                    .Columns(r => new { r.Id, r.Name, r.Qty, r.UpdatedBy, r.UpdatedAt })
                    .Values(new SmokeAuditRow { Id = 3, Name = "three", Qty = 3, UpdatedBy = null, UpdatedAt = null })
                    .Execute();

                Assert.Equal(1, affected);

                // ★ 回读：库里的值必须是审计写的那一个
                Assert.Equal("audit-insert", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "updated_by") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 3"));

                // 没被审计的列原样（不能顺手改坏别的列）
                Assert.Equal("three", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 3"));
            });
        }

        // ─────────────────────────── UPDATE ───────────────────────────

        /// <summary>
        /// <b>更新时间戳</b>：最常见的审计用法，回读必须接近「现在」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_时间戳改写真的落库(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                // Kind = Unspecified：Npgsql 拒绝把 Kind=Utc 的 DateTime 写进 timestamp without time zone，
                // 而 SQL Server / Oracle / MySQL / SQLite 也不关心 Kind —— 用 Unspecified 才是五库都认的形态。
                DateTime stamp = new DateTime(2026, 11, 6, 3, 30, 0, DateTimeKind.Unspecified);

                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Kind == AopAuditKind.Update && e.Column.PropertyName == "UpdatedAt" && e.NewValue == null)
                    {
                        e.NewValue = stamp;
                    }
                };

                int affected = db.Update<SmokeAuditRow>()
                    .Set(r => r.UpdatedAt, (DateTime?)null)
                    .Where(r => r.Id == 1)
                    .Execute();

                Assert.Equal(1, affected);

                DateTime? stored = db.Ado.SqlScalar<DateTime>(
                    "SELECT " + Col(engine, "updated_at") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 1");

                // 各库时间精度不同（Oracle TIMESTAMP / MySQL datetime(6) / SQLite 文本），
                // 差 1 秒内即视为一致 —— 断言的是「改写值到了库里」，不是「精度无损」。
                Assert.NotNull(stored);
                Assert.True(Math.Abs((stored.Value - stamp).TotalSeconds) < 1.0,
                    "落库时间 " + stored.Value.ToString("O") + " 与审计值 " + stamp.ToString("O") + " 差超过 1 秒");
            });
        }

        /// <summary>
        /// <b>实体批量：每行审计成不同的值 → 库里必须各自不同</b>。
        /// <para>
        /// 这条是「CASE 合并陷阱」的真库证明：若框架先判断「整块两行原值相同（都 NULL）」
        /// 再渲染成一条常量 SET，那么第 2 行会拿到第 1 行的值 —— 影响行数仍是 2、事件也正常，
        /// <b>只有回读能发现</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_实体批量_逐行不同值各自落库(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Kind == AopAuditKind.Update && e.Column.PropertyName == "Qty")
                    {
                        e.NewValue = e.RowIndex == 0 ? 100 : 200;
                    }
                };

                SmokeAuditRow a = new SmokeAuditRow { Id = 1, Name = "one", Qty = 0 };
                SmokeAuditRow b = new SmokeAuditRow { Id = 2, Name = "two", Qty = 0 };

                int affected = db.Update<SmokeAuditRow>()
                    .Set(r => r.Qty)
                    .Values(new[] { a, b })
                    .Execute();

                Assert.Equal(2, affected);

                Assert.Equal(100, db.Ado.SqlScalar<int>(
                    "SELECT " + Col(engine, "qty") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 1"));

                Assert.Equal(200, db.Ado.SqlScalar<int>(
                    "SELECT " + Col(engine, "qty") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 2"));
            });
        }

        // ─────────────────────────── UPSERT ───────────────────────────

        /// <summary>
        /// <b>UPSERT：类别是 <c>Upsert</c>，且改写对冲突分支同样生效</b>。
        /// <para>
        /// 冲突行（id=1 已存在）走 UPDATE 分支，值同样来自那组参数 ——
        /// 所以审计改写在这里必须是"一次决议、两个分支共享"，回读证明这一点。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 冲突合并_类别是Upsert且改写落库(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<AopAuditKind> kinds = new List<AopAuditKind>();

                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    kinds.Add(e.Kind);
                    if (e.Column.PropertyName == "Name")
                    {
                        e.NewValue = "audited";
                    }
                };

                db.Upsert<SmokeAuditRow>()
                    .Values(new SmokeAuditRow { Id = 1, Name = "incoming", Qty = 9 })
                    .On(r => r.Id)
                    .Execute();

                // ① 类别必须自报 Upsert（报成 Insert/Update 都会让「两个分支」的判断失真）
                //    每列一次事件 ⇒ 插入列数那么多条（Id / Name / Qty / UpdatedBy / UpdatedAt）
                Assert.NotEmpty(kinds);
                Assert.All(kinds, k => Assert.Equal(AopAuditKind.Upsert, k));
                Assert.Equal(5, kinds.Count);

                // ② 冲突分支真的用了审计后的值
                Assert.Equal("audited", db.Ado.SqlScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Ref(engine)
                    + " WHERE " + Col(engine, "id") + " = 1"));
            });
        }

        // ─────────────────────────── 脚手架 ───────────────────────────

        private static string Ref(DbEngine engine)
        {
            return RefOf(engine, TableName);
        }

        private static string RefOf(DbEngine engine, string table)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[" + table + "]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`" + table + "`";

                case DbEngine.Oracle:
                case DbEngine.Sqlite:
                    return "\"waahdbltest_" + table + "\"";

                default:
                    return "\"waahdbltest\".\"" + table + "\"";
            }
        }

        /// <summary>列引用：Oracle 的列是带引号的小写建的，裸写会被折成大写（ORA-00904）。</summary>
        private static string Col(DbEngine engine, string name)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[" + name + "]";

                case DbEngine.MySql:
                    return "`" + name + "`";

                default:
                    return "\"" + name + "\"";
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [name] nvarchar(20) NOT NULL, [qty] int NOT NULL,"
                        + " [updated_by] nvarchar(20) NULL, [updated_at] datetime2 NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NOT NULL, `qty` int NOT NULL,"
                        + " `updated_by` varchar(20) NULL, `updated_at` datetime(6) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20) NOT NULL, \"qty\" NUMBER(10) NOT NULL,"
                        + " \"updated_by\" VARCHAR2(20), \"updated_at\" TIMESTAMP)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NOT NULL, \"qty\" INTEGER NOT NULL,"
                        + " \"updated_by\" TEXT, \"updated_at\" DATETIME)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NOT NULL, \"qty\" int NOT NULL,"
                        + " \"updated_by\" varchar(20) NULL, \"updated_at\" timestamp NULL)";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`";

                case DbEngine.Oracle:
                    // ORA-00942 = 表不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }
    }

    /// <summary>值审计真库用例的表（<c>waahdbltest.smoke_audit</c>；Oracle / SQLite 折叠成 <c>waahdbltest_smoke_audit</c>）。</summary>
    [Table("smoke_audit", Schema = RealDbTargets.TestSchema)]
    public class SmokeAuditRow
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 20)]
        public string Name { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }

        [Column(Name = "updated_by", Length = 20)]
        public string UpdatedBy { get; set; }

        [Column(Name = "updated_at")]
        public DateTime? UpdatedAt { get; set; }
    }
}
