using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 可空列真库用例用的表：<c>waahdbltest.smoke_null</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_null</c>）。
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀会被数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_null", Schema = RealDbTargets.TestSchema)]
    public class SmokeNullableRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>可空数值列（第 2 行为 NULL）。</summary>
        [Column(Name = "num")]
        public int? Num { get; set; }

        /// <summary>可空文本列（第 2 行为 NULL）。</summary>
        [Column(Name = "txt", Length = 20)]
        public string Txt { get; set; }
    }

    /// <summary>
    /// <b>可空列的 <c>.HasValue</c> / <c>.Value</c></b>（V81g）在五库真跑。
    /// <para>
    /// <b>映射</b>：<c>.HasValue</c>（谓词位）→ <c>col IS NOT NULL</c>；<c>.Value</c> → 该列本身。
    /// <b>为什么必须真库验</b>：<c>IS NOT NULL</c> 的 NULL 三值逻辑在各库一致，但
    /// 「<c>.Value</c> 翻成列之后 NULL 怎么传播」必须看真结果 —— 断言的是<b>读回来的值</b>，
    /// 而不是「SQL 里没出现 .Value 字样」。
    /// </para>
    /// <para>
    /// 种子：<c>id=1 num=42 txt='x'</c>；<c>id=2 num=NULL txt=NULL</c>。
    /// </para>
    /// </summary>
    public class NullableMemberRealDbTests
    {
        private const string TableName = "smoke_null";

        /// <summary>建表 + 两行种子（一行全有值、一行全 NULL）→ 跑用例 → 删表。</summary>
        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeNullableRow>().Values(new List<SmokeNullableRow>
                    {
                        new SmokeNullableRow { Id = 1, Num = 42, Txt = "x" },
                        new SmokeNullableRow { Id = 2, Num = null, Txt = null }
                    }).Execute();

                    Assert.Equal(2L, db.From<SmokeNullableRow>("c").Count());

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>.HasValue</c> 翻成 <c>IS NOT NULL</c></b>：有值 1 行、无值 1 行。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可空HasValue_按有无值筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(1L, db.From<SmokeNullableRow>("c")
                    .Where(x => x.Num.HasValue)
                    .Count());

                Assert.Equal(1L, db.From<SmokeNullableRow>("c")
                    .Where(x => !x.Num.HasValue)
                    .Count());

                // 反向确认命中的是哪一行（不是「恰好 1 行」）
                Assert.Equal(1, db.From<SmokeNullableRow>("c")
                    .Where(x => x.Num.HasValue)
                    .Select(x => x.Id)
                    .Single());
            });
        }

        /// <summary>
        /// <b><c>.Value</c> 就是该列</b>：能参与比较（<c>&gt; 10</c> 只命中 42 那行），
        /// 也能正常投影（先筛掉 NULL 行再投影）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可空Value_能比较也能投影(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                // 三值逻辑：NULL 不满足 > 10，所以只有 1 行
                Assert.Equal(1L, db.From<SmokeNullableRow>("c")
                    .Where(x => x.Num.Value > 10)
                    .Count());

                var rows = db.From<SmokeNullableRow>("c")
                    .Where(x => x.Num.Value > 10)
                    .Select(x => new { x.Id, V = x.Num.Value })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(42, rows[0].V);
            });
        }

        /// <summary>
        /// <b><c>.Value</c> 不做判空 —— 这正是「不静默降级」的守卫在起作用</b>。
        /// <para>
        /// SQL 里 <c>x.Num.Value</c> 就是那一列，NULL 照常传回来；而 C# 侧投影成员的类型是
        /// <c>int</c>（<c>.Value</c> 的静态类型），把 NULL 塞进非空值类型会被静默变成 0。
        /// 本库在物化阶段<b>直接抛</b>（<c>NULL 无法装进非空值类型成员</c>）而不是给个 0。
        /// </para>
        /// <para>
        /// 这条把「<c>.Value</c> 在 SQL 里不判空」这件事<b>钉成可观测行为</b>：
        /// 想要 NULL 就投影可空成员（<c>x.Num</c>），想要跳过 NULL 就先
        /// <c>x.Num != null &amp;&amp; x.Num.Value &gt; 10</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可空Value_不判空_读NULL行会触发物化守卫(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException error =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<SmokeNullableRow>("c")
                            .Select(x => new { x.Id, V = x.Num.Value })
                            .ToList();
                    });

                Assert.Contains("NULL", error.Message);
                Assert.Contains("非空值类型", error.Message);
            });
        }

        /// <summary>
        /// <b>可空文本列也用同一套</b>：<c>.HasValue</c> / <c>.Value</c> 与类型无关
        /// （判据是「列是 <c>Nullable&lt;T&gt;</c>」还是「引用类型」——这里验的是
        /// <c>{get;set;}</c> 的 <c>string</c> 列上 <c>.Value</c> 根本不存在，所以只测判空）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可空文本列_只用判空就能筛(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                // 参考实现：`x.Txt != null`（这是 V81g 之前唯一能写的形态）
                Assert.Equal(1L, db.From<SmokeNullableRow>("c")
                    .Where(x => x.Txt != null)
                    .Count());

                // 与 `.HasValue` 族等价（Num 与 Txt 的空值性一致，两列的命中行应相同）
                Assert.Equal(
                    db.From<SmokeNullableRow>("c").Where(x => x.Txt != null).Select(x => x.Id).ToList(),
                    db.From<SmokeNullableRow>("c").Where(x => x.Num.HasValue).Select(x => x.Id).ToList());
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [num] int NULL, [txt] nvarchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `num` int NULL, `txt` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"num\" NUMBER(10), \"txt\" VARCHAR2(20))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"num\" INTEGER NULL, \"txt\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"num\" int NULL, \"txt\" varchar(20) NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }
}
