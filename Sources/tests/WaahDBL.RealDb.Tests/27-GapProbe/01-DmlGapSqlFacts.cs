using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.GapProbe
{
    /// <summary>
    /// 五项 DML 缺口的<b>真库语法事实</b>（原生 SQL，不经 ORM 翻译层）。
    /// <para>
    /// 这一组不是「ORM 行为对不对」，而是「这件事在五家数据库上到底怎么写」——
    /// 它是「要不要做、要做几个方言分支」的唯一硬依据。每条断言都是实测产物，
    /// 将来若某家数据库改了口径，这里会红，提醒回来改能力位而不是继续按旧假设渲染。
    /// </para>
    /// <para>
    /// 五项：① 冲突即跳过（DO NOTHING）② <c>FROM (VALUES …)</c> 常量表源
    /// ③ <c>SET col = DEFAULT</c> ④ 量化比较 <c>ALL/ANY/SOME</c> ⑤ <c>INSERT … DEFAULT VALUES</c>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DmlGapSqlFactsTests
    {
        private const string Table = "smoke_gap";
        private const string DefaultOnlyTable = "smoke_gapd";

        // ───────────────────────────── 环境 ─────────────────────────────

        private static string Rel(DbEngine engine, string table)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table);
        }

        private static string Col(DbEngine engine, string column)
        {
            return RealDbTargets.Quote(engine, column);
        }

        private static string Ddl(DbEngine engine)
        {
            string t = Rel(engine, Table);
            string d = Rel(engine, DefaultOnlyTable);

            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE " + t + " ([id] int NOT NULL PRIMARY KEY,"
                        + " [name] nvarchar(20) NOT NULL DEFAULT N'auto', [qty] int NOT NULL DEFAULT 7, [nqty] int NULL);"
                        + " CREATE TABLE " + d + " ([name] nvarchar(20) NOT NULL DEFAULT N'auto', [qty] int NOT NULL DEFAULT 7)";

                case DbEngine.MySql:
                    return "CREATE TABLE " + t + " (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NOT NULL DEFAULT 'auto', `qty` int NOT NULL DEFAULT 7, `nqty` int NULL);"
                        + " CREATE TABLE " + d + " (`name` varchar(20) NOT NULL DEFAULT 'auto', `qty` int NOT NULL DEFAULT 7)";

                case DbEngine.Oracle:
                    // Oracle 不允许一条命令多条语句 ⇒ 第二张表另发（见 WithTables）。
                    return "CREATE TABLE " + t + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20) DEFAULT 'auto' NOT NULL, \"qty\" NUMBER(10) DEFAULT 7 NOT NULL,"
                        + " \"nqty\" NUMBER(10) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE " + t + " (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NOT NULL DEFAULT 'auto', \"qty\" INTEGER NOT NULL DEFAULT 7, \"nqty\" INTEGER NULL);"
                        + " CREATE TABLE " + d + " (\"name\" TEXT NOT NULL DEFAULT 'auto', \"qty\" INTEGER NOT NULL DEFAULT 7)";

                default:
                    return "CREATE TABLE " + t + " (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NOT NULL DEFAULT 'auto', \"qty\" int NOT NULL DEFAULT 7, \"nqty\" int NULL);"
                        + " CREATE TABLE " + d + " (\"name\" varchar(20) NOT NULL DEFAULT 'auto', \"qty\" int NOT NULL DEFAULT 7)";
            }
        }

        private static string DropDdl(DbEngine engine, string table)
        {
            string t = Rel(engine, table);

            switch (engine)
            {
                case DbEngine.Oracle:
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + t.Replace("'", "''") + "';"
                        + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                default:
                    return "DROP TABLE IF EXISTS " + t;
            }
        }

        /// <summary>建两张表 + 灌三行种子（id=1 有 nqty=5；id=2 的 nqty 为 NULL；id=3 普通行）。</summary>
        private static void WithTables(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Quietly(db, DropDdl(engine, Table));
                Quietly(db, DropDdl(engine, DefaultOnlyTable));

                db.Ado.ExecuteSql(Ddl(engine));
                if (engine == DbEngine.Oracle)
                {
                    db.Ado.ExecuteSql(
                        "CREATE TABLE \"" + "waahdbltest_" + DefaultOnlyTable + "\" (\"name\" VARCHAR2(20) DEFAULT 'auto' NOT NULL,"
                        + " \"qty\" NUMBER(10) DEFAULT 7 NOT NULL)");
                }

                try
                {
                    string t = Rel(engine, Table);
                    db.Ado.ExecuteNonQuery("INSERT INTO " + t + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ", " + Col(engine, "qty") + ", " + Col(engine, "nqty")
                        + ") VALUES (1, 'one', 10, 5)");
                    db.Ado.ExecuteNonQuery("INSERT INTO " + t + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ", " + Col(engine, "qty") + ", " + Col(engine, "nqty")
                        + ") VALUES (2, 'nullrow', 20, NULL)");
                    db.Ado.ExecuteNonQuery("INSERT INTO " + t + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ", " + Col(engine, "qty") + ", " + Col(engine, "nqty")
                        + ") VALUES (3, 'three', 30, 3)");

                    body(db);
                }
                finally
                {
                    Quietly(db, DropDdl(engine, Table));
                    Quietly(db, DropDdl(engine, DefaultOnlyTable));
                }
            }
        }

        private static void Quietly(WaahDBLContext db, string sql)
        {
            try
            {
                db.Ado.ExecuteSql(sql);
            }
            catch
            {
                // 清理失败不影响结论（真建不出来会在下一步报出来）。
            }
        }

        private static void Execute(WaahDBLContext db, string sql)
        {
            db.Ado.ExecuteNonQuery(sql);
        }

        private static long Scalar(WaahDBLContext db, string sql)
        {
            return Convert.ToInt64(db.Ado.ExecuteScalar(sql));
        }

        /// <summary>断言这条 SQL 在该引擎上<b>执行成功</b>，失败信息里带原文（否则红得没法定位）。</summary>
        private static void AssertAccepted(WaahDBLContext db, DbEngine engine, string sql)
        {
            try
            {
                db.Ado.ExecuteNonQuery(sql);
            }
            catch (Exception ex)
            {
                Assert.Fail(RealDbTargets.DisplayName(engine) + " 本应接受这条 SQL，但抛了 "
                    + ex.GetType().Name + "：" + ex.Message + "\nSQL: " + sql);
            }
        }

        /// <summary>断言这条 SQL 在该引擎上<b>被拒绝</b>（语法/方言不支持）。</summary>
        private static void AssertRejected(WaahDBLContext db, DbEngine engine, string sql)
        {
            Exception caught = null;
            try
            {
                db.Ado.ExecuteNonQuery(sql);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            Assert.True(caught != null,
                RealDbTargets.DisplayName(engine) + " 本应拒绝这条 SQL，却执行成功了（口径已变，回去改能力位）\nSQL: " + sql);
        }

        // ═════════════════ P3：UPDATE … SET col = DEFAULT ═════════════════

        /// <summary>
        /// <b>四项事实</b>：<c>SET col = DEFAULT</c> 四家支持、<b>SQLite 语法拒绝</b>；
        /// 而加括号的 <c>(DEFAULT)</c>（<c>Sql.Raw</c> 的产物形态）<b>只有 PostgreSQL 接受</b>。
        /// <para>
        /// 后者是本轮最关键的结论：想在现有 API 上用 <c>Set(o =&gt; o.Status, o =&gt; Sql.Raw&lt;string&gt;("DEFAULT"))</c>
        /// 绕过缺口的做法，在 SS / MySQL / Oracle / SQLite 上都是<b>语法错</b>（<c>Sql.Raw</c> 一律包一层括号），
        /// 所以这不是「差个便利方法」，而是真的没有表达途径。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P3_SetDefault_裸DEFAULT四家支持_SQLite拒绝_括号形态仅PG接受(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string t = Rel(engine, Table);
                string setDefault = "UPDATE " + t + " SET " + Col(engine, "name") + " = DEFAULT WHERE "
                    + Col(engine, "id") + " = 1";
                string setParenthesized = "UPDATE " + t + " SET " + Col(engine, "name") + " = (DEFAULT) WHERE "
                    + Col(engine, "id") + " = 1";

                if (engine == DbEngine.Sqlite)
                {
                    AssertRejected(db, engine, setDefault);
                    AssertRejected(db, engine, setParenthesized);
                }
                else
                {
                    AssertAccepted(db, engine, setDefault);

                    // 被 SET 的列真的回到 DEFAULT 值 'auto'（不是「语法通过、值没变」）。
                    Assert.Equal("auto", Convert.ToString(db.Ado.ExecuteScalar(
                        "SELECT " + Col(engine, "name") + " FROM " + t + " WHERE " + Col(engine, "id") + " = 1")));

                    if (engine == DbEngine.PostgreSql)
                    {
                        AssertAccepted(db, engine, setParenthesized);
                    }
                    else
                    {
                        AssertRejected(db, engine, setParenthesized);
                    }
                }
            });
        }

        // ═══════════════ P5：INSERT … DEFAULT VALUES ═══════════════

        /// <summary>
        /// <b>三种写法各有各的地盘</b>（全默认行在五家没有共同形态）：
        /// <list type="bullet">
        /// <item><c>INSERT … DEFAULT VALUES</c> —— SQL Server / PostgreSQL / SQLite；</item>
        /// <item><c>INSERT … () VALUES ()</c> —— <b>仅 MySQL</b>；</item>
        /// <item><c>INSERT … (c1, c2) VALUES (DEFAULT, DEFAULT)</c> —— SS / MySQL / PG / Oracle，
        /// <b>SQLite 拒绝</b>（它的 VALUES 里不允许出现 DEFAULT 关键字）。</item>
        /// </list>
        /// <para>
        /// ⇒ 真要实现 <c>InsertDefault()</c>，至少要三条渲染分支；SQLite 只能靠 <c>DEFAULT VALUES</c>，
        /// 也就是「所有列都有默认值」这一前提必须由调用方保证（或由元数据校验）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P5_InsertDefault_三种写法各有地盘(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string d = Rel(engine, DefaultOnlyTable);
                string defaultValues = "INSERT INTO " + d + " DEFAULT VALUES";
                string emptyParens = "INSERT INTO " + d + " () VALUES ()";
                string enumerateDefaults = "INSERT INTO " + d + " (" + Col(engine, "name") + ", " + Col(engine, "qty")
                    + ") VALUES (DEFAULT, DEFAULT)";

                if (engine == DbEngine.MySql)
                {
                    AssertRejected(db, engine, defaultValues);
                    AssertAccepted(db, engine, emptyParens);
                }
                else if (engine == DbEngine.Oracle)
                {
                    // Oracle 两种「省略列」都不认 —— 只能把每一列都列出来再给 DEFAULT。
                    AssertRejected(db, engine, defaultValues);
                    AssertRejected(db, engine, emptyParens);
                }
                else
                {
                    AssertAccepted(db, engine, defaultValues);
                    AssertRejected(db, engine, emptyParens);
                }

                int accepted;
                if (engine == DbEngine.Sqlite)
                {
                    AssertRejected(db, engine, enumerateDefaults);
                    accepted = 1;      // 只剩 DEFAULT VALUES
                }
                else
                {
                    AssertAccepted(db, engine, enumerateDefaults);
                    accepted = engine == DbEngine.Oracle ? 1 : 2;
                }

                // 真插进去了（不是「语法通过、没写行」）。
                Assert.Equal((long)accepted, Scalar(db, "SELECT COUNT(*) FROM " + d));
                Assert.Equal("auto", Convert.ToString(db.Ado.ExecuteScalar(
                    "SELECT " + Col(engine, "name") + " FROM " + d + " WHERE " + Col(engine, "qty") + " = 7")));
            });
        }

        // ═══════════════ P2：FROM (VALUES …) 常量表源 ═══════════════

        /// <summary>
        /// <b>列别名列表 <c>AS v(id, qty)</c> 只有 SQL Server / PostgreSQL 接受</b>；
        /// SQLite 认值列表但不认列别名列表；MySQL 8.0.19+ 要写 <c>VALUES ROW(…)</c>；
        /// Oracle <b>完全没有</b> VALUES 表构造器。
        /// <para>
        /// ⇒ 这是 <b>D142 判定「不做 `FROM (VALUES …)` 常量表源」的事实依据之一</b>。
        /// 断言保留：将来若重启该项，直接复用这条事实（那时才需要改成正向断言）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P2_FromValues_列别名列表仅SS与PG接受(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string sql = "SELECT SUM(v." + Col(engine, "qty") + ") FROM (VALUES (1, 10), (2, 20)) AS v("
                    + Col(engine, "id") + ", " + Col(engine, "qty") + ")";

                if (engine == DbEngine.SqlServer || engine == DbEngine.PostgreSql)
                {
                    Assert.Equal(30L, Scalar(db, sql));
                }
                else
                {
                    AssertRejected(db, engine, sql);
                }
            });
        }

        /// <summary>
        /// <b>兜底形态 <c>SELECT … UNION ALL SELECT …</c> 是唯一接近通用的写法</b>：
        /// SS / MySQL / PG / SQLite 直接可用（无需 FROM），<b>Oracle 每个分支都要 <c>FROM dual</c></b>。
        /// <para>
        /// ⇒ <b>D142 的结论</b>：这项不做；将来若重启，唯一正确形态就是统一渲染成 <c>UNION ALL</c> 派生表
        /// （两套：有 dual / 无 dual），因为它同时解决了「列名」问题 ——
        /// 见下一条：派生 VALUES 的列名在各方言是 <c>column1</c> / <c>column_0</c>，无法统一。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P2_FromValues_UNION_ALL兜底四家直接可用_Oracle需dual(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string withoutDual = "SELECT SUM(x." + Col(engine, "qty") + ") FROM (SELECT 1 AS "
                    + Col(engine, "id") + ", 10 AS " + Col(engine, "qty")
                    + " UNION ALL SELECT 2, 20) x";
                string withDual = "SELECT SUM(x." + Col(engine, "qty") + ") FROM (SELECT 1 AS "
                    + Col(engine, "id") + ", 10 AS " + Col(engine, "qty") + " FROM dual"
                    + " UNION ALL SELECT 2, 20 FROM dual) x";

                if (engine == DbEngine.Oracle)
                {
                    AssertRejected(db, engine, withoutDual);
                    Assert.Equal(30L, Scalar(db, withDual));
                }
                else
                {
                    Assert.Equal(30L, Scalar(db, withoutDual));
                }
            });
        }

        /// <summary>
        /// <b>派生 VALUES 的列名不可移植</b>：SQLite 是 <c>column1/column2</c>、MySQL 是 <c>column_0/column_1</c>
        /// （0 基），而 SS 压根不给列名（必须用 <c>AS v(a,b)</c>）。
        /// <para>
        /// ⇒ 这是「不做原生 VALUES、只考虑 UNION ALL」的直接原因：任何实现都<b>必须</b>由调用方
        /// 显式给列名并渲染成别名，不能依赖方言的默认列名。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P2_派生Values的默认列名各方言不同(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                if (engine == DbEngine.Sqlite)
                {
                    Assert.Equal(1L, Scalar(db, "SELECT COUNT(*) FROM (VALUES (1, 10), (2, 20)) v WHERE v.column2 = 20"));
                }
                else if (engine == DbEngine.MySql)
                {
                    Assert.Equal(1L, Scalar(db, "SELECT COUNT(*) FROM (VALUES ROW(1, 10), ROW(2, 20)) v WHERE v.column_1 = 20"));
                }
                else if (engine == DbEngine.SqlServer)
                {
                    // SS 连「没列名」都不放过：必须 AS v(a,b)。
                    AssertRejected(db, engine, "SELECT COUNT(*) FROM (VALUES (1, 10), (2, 20)) v");
                }
                else if (engine == DbEngine.Oracle)
                {
                    // Oracle 没有 VALUES 表构造器（上一条已钉住），这里再确认「默认列名」也无从谈起。
                    AssertRejected(db, engine, "SELECT COUNT(*) FROM (VALUES (1, 10), (2, 20)) v WHERE v.column2 = 20");
                }
                else
                {
                    // PG 用 column1/column2。
                    Assert.Equal(1L, Scalar(db, "SELECT COUNT(*) FROM (VALUES (1, 10), (2, 20)) v WHERE v.column2 = 20"));
                }
            });
        }

        // ═══════════════ P4：量化比较 ALL / ANY / SOME ═══════════════

        /// <summary>
        /// <b>四家原生支持 <c>ALL</c> / <c>ANY</c> / <c>SOME</c>，SQLite 三家全不支持</b>。
        /// <para>
        /// 这是本轮唯一「四家一句话、一家完全没有」的缺口，且 SQLite 没有等价关键字
        /// （只能改写成 EXISTS / NOT EXISTS —— 但见下一条：改写对 NULL 不等价）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P4_量化比较_四家支持_SQLite拒绝(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string t = Rel(engine, Table);
                string[] keywords = new string[] { "ALL", "ANY", "SOME" };

                for (int i = 0; i < keywords.Length; i++)
                {
                    string sql = "SELECT COUNT(*) FROM " + t + " WHERE " + Col(engine, "qty") + " > " + keywords[i]
                        + " (SELECT " + Col(engine, "qty") + " FROM " + t + " WHERE " + Col(engine, "qty") + " < 100)";

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertRejected(db, engine, sql);
                    }
                    else
                    {
                        // 30 > ALL(10,20) 为假、30 > ANY(10,20) 为真 ⇒ 直接钉住语义没被误读。
                        long expected = keywords[i] == "ALL" ? 0L : 2L;
                        Assert.Equal(expected, Scalar(db, sql));
                    }
                }
            });
        }

        /// <summary>
        /// <b><c>ALL</c> 不能改写成 <c>NOT EXISTS</c></b>：表里只要有一个 NULL，
        /// 原生 <c>10 &gt; ALL (…)</c> 是 UNKNOWN（谓词不为真 ⇒ 0 行），
        /// 而 <c>NOT EXISTS (… WHERE NOT (10 &gt; nqty))</c> 会把 NULL 行「漏过去」（⇒ 3 行）。
        /// <para>
        /// 这条决定了 SQLite 上<b>不能</b>做「自动降级成 EXISTS」——那正是本库最恨的静默错结果。
        /// <b>★ 最终处置（D205）：不提供量化比较 API</b>（不新增方法、不新增能力位）。
        /// 理由是三条同时成立：SQLite 连语法都没有、<c>ALL</c> 的 EXISTS 改写对 NULL 不等价、
        /// 空集语义反直觉。替代路径是本库已有的 <c>q.Any()</c> / <c>!q.Any()</c>。
        /// 本用例保留为<b>事实记录</b>：将来若有人主张「加个 API 顺手降级成 EXISTS」，
        /// 先把这条的 0 行 vs 3 行解释清楚。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P4_ALL改写NOT_EXISTS对NULL不等价(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string t = Rel(engine, Table);

                // 别名不带 AS —— Oracle 不接受 FROM t AS q。
                string allNative = "SELECT COUNT(*) FROM " + t + " WHERE 10 > ALL (SELECT "
                    + Col(engine, "nqty") + " FROM " + t + ")";
                string notExistsRewrite = "SELECT COUNT(*) FROM " + t + " WHERE NOT EXISTS (SELECT 1 FROM " + t
                    + " q WHERE NOT (10 > q." + Col(engine, "nqty") + "))";

                if (engine == DbEngine.Sqlite)
                {
                    // SQLite 没有 ALL，只有改写形态可用 —— 而这恰好说明它「看起来能用、语义已偏」。
                    AssertRejected(db, engine, allNative);
                    Assert.Equal(3L, Scalar(db, notExistsRewrite));
                }
                else
                {
                    // 原生是 0 行（NULL 使整体为 UNKNOWN），改写是 3 行 —— 两者不等价。
                    Assert.Equal(0L, Scalar(db, allNative));
                    Assert.Equal(3L, Scalar(db, notExistsRewrite));
                }
            });
        }

        // ═══════════════ P1：冲突即跳过（DO NOTHING）═══════════════

        /// <summary>
        /// <b>五家都能表达「冲突即跳过」，但形态是 4 种</b>：
        /// PG / SQLite 用 <c>ON CONFLICT … DO NOTHING</c>；MySQL 用 <c>INSERT IGNORE</c>
        /// （或 <c>ON DUPLICATE KEY UPDATE col = col</c>）；SS / Oracle 用<b>省略 <c>WHEN MATCHED</c></b> 的 MERGE。
        /// <para>
        /// 语义差异（实现时必须写进文档，不能假装统一）：
        /// MySQL 的 <c>INSERT IGNORE</c> 会把<b>所有</b>错误降级成警告（截断、类型不符也静默），
        /// 不只冲突；<c>ODKU col=col</c> 仍然算一次 UPDATE（触发 UPDATE 触发器、消耗自增）。
        /// SS / Oracle 省略 <c>WHEN MATCHED</c> 与 PG / SQLite 的 <c>DO NOTHING</c> 最接近「什么都不做」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void P1_冲突即跳过_五家形态不同但都能表达(DbEngine engine)
        {
            WithTables(engine, delegate(WaahDBLContext db)
            {
                string t = Rel(engine, Table);
                string readback = "SELECT " + Col(engine, "qty") + " FROM " + t + " WHERE " + Col(engine, "id") + " = 1";

                if (engine == DbEngine.PostgreSql || engine == DbEngine.Sqlite)
                {
                    Execute(db, "INSERT INTO " + t + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (1, 'dup', 99) ON CONFLICT ("
                        + Col(engine, "id") + ") DO NOTHING");
                }
                else if (engine == DbEngine.MySql)
                {
                    // 两种都验：INSERT IGNORE 与 ODKU 自赋值。
                    Execute(db, "INSERT IGNORE INTO " + t + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (1, 'dup', 99)");
                    Execute(db, "INSERT INTO " + t + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (1, 'dup', 99) ON DUPLICATE KEY UPDATE "
                        + Col(engine, "id") + " = " + Col(engine, "id"));
                }
                else if (engine == DbEngine.SqlServer)
                {
                    Execute(db, "MERGE INTO " + t + " AS target"
                        + " USING (SELECT 1 AS id, 'dup' AS name, 99 AS qty) AS src"
                        + " ON target.[id] = src.id"
                        + " WHEN NOT MATCHED THEN INSERT ([id], [name], [qty]) VALUES (src.id, src.name, src.qty);");
                }
                else
                {
                    Execute(db, "MERGE INTO " + t + " target"
                        + " USING (SELECT 1 AS id, 'dup' AS name, 99 AS qty FROM dual) src"
                        + " ON (target.\"id\" = src.id)"
                        + " WHEN NOT MATCHED THEN INSERT (\"id\", \"name\", \"qty\") VALUES (src.id, src.name, src.qty)");
                }

                // 冲突行没被改写：qty 仍是 10，name 也不是 'dup'。
                Assert.Equal(10L, Scalar(db, readback));
                Assert.NotEqual("dup", Convert.ToString(db.Ado.ExecuteScalar(
                    "SELECT " + Col(engine, "name") + " FROM " + t + " WHERE " + Col(engine, "id") + " = 1")));
            });
        }
    }
}
