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
    /// 反转真库用例用的表：<c>waahdbltest.smoke_rev</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_rev</c>）。
    /// <para>
    /// 五行种子各钉一件事：<c>"abc中"</c>（多字节不拆）、<c>"ab  "</c>（尾随空格变前导）、
    /// <c>NULL</c>（空值进空值出）、<c>""</c>（空串）、<c>"a😀b"</c>（非 BMP 字符）。
    /// </para>
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀会被数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_rev", Schema = RealDbTargets.TestSchema)]
    public class SmokeRevRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测文本。</summary>
        [Column(Name = "txt", Length = 50)]
        public string Txt { get; set; }
    }

    /// <summary>
    /// <b><c>Sql.Func.Reverse</c> 真库用例</b>（D362 / D363）：五家全部可用，但<b>实现方式三家原生、两家展开</b>。
    /// <para>
    /// <b>三家原生</b>：PostgreSQL / MySQL 按<b>字符</b>倒排；SQL Server 按 <b>UTF-16 码元</b>
    /// （中文没问题，<b>emoji 会拆</b>—— 它的固有限制，修不了）。
    /// </para>
    /// <para>
    /// <b>两家展开</b>（D363）：
    /// Oracle 原生 <c>REVERSE</c> 按<b>字节</b>倒排（中文乱码），改用
    /// <c>CONNECT BY LEVEL + LISTAGG(… ORDER BY LEVEL DESC)</c>；
    /// SQLite 没有该函数，改用「递归 CTE 逐字符累加」。
    /// </para>
    /// <para>
    /// <b>为什么必须真库</b>：展开式的两处只有跑起来才知道对不对 ——
    /// ① 递归的<b>基准情形</b>（<c>NULL</c> / 空串）是否给出与原生意义一致的 NULL 与 <c>''</c>；
    /// ② 拼接顺序（Oracle 的 <c>ORDER BY LEVEL DESC</c>、SQLite 只取 <c>i = 0</c> 那行）。
    /// 这两种错都<b>渲染得出来、金样看不出</b>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ReverseValueTests
    {
        private const string TableName = "smoke_rev";

        /// <summary>建表 + 五行种子 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    List<SmokeRevRow> rows = new List<SmokeRevRow>
                    {
                        new SmokeRevRow { Id = 1, Txt = "abc中" },
                        new SmokeRevRow { Id = 2, Txt = "ab  " },       // 两个尾随空格
                        new SmokeRevRow { Id = 3, Txt = null },         // NULL
                        new SmokeRevRow { Id = 5, Txt = "a\U0001F600b" } // 非 BMP：emoji
                    };

                    // ★ Oracle 不能往 VARCHAR2 写 ""（EmptyStringWriteGuard，D186）：'' 就是 NULL。
                    //   所以「空串」这一行只在其余四家存在；Oracle 的空串语义由 NULL 那一行覆盖。
                    if (engine != DbEngine.Oracle)
                    {
                        rows.Add(new SmokeRevRow { Id = 4, Txt = string.Empty });
                    }

                    db.InsertInto<SmokeRevRow>().Values(rows).Execute();

                    // 种子里带中文 ⇒ 顺手确认这一列真的按字符存进去了（latin1 列会在这里红）。
                    SmokeRevRow seed = db.From<SmokeRevRow>("c").Where(x => x.Id == 1).Select(x => x).Single();
                    Assert.Equal("abc中", seed.Txt);

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>基本反转，且多字节字符不被拆</b>：<c>"abc中"</c> → <c>"中cba"</c>；
        /// 再反转一次必须还原（位置逐一对应，不只是「字符集合相同」）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_基本反转_多字节不拆(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeRevRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new
                    {
                        Once = Sql.Func.Reverse(x.Txt),
                        Twice = Sql.Func.Reverse(Sql.Func.Reverse(x.Txt))
                    })
                    .Single();

                Assert.Equal("中cba", row.Once);
                Assert.Equal("abc中", row.Twice);
            });
        }

        /// <summary>
        /// <b>尾随空格不被吃掉</b>：<c>Reverse("ab  ")</c> = <c>"  ba"</c>。
        /// <para>
        /// ★ 这条专治「顺手加 <c>RTRIM</c>」的写法：那样会得到 <c>"ba"</c>，
        /// 长度从 4 变 2，且前导空格消失 —— 静默错值。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_尾随空格变前导空格(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string value = db.From<SmokeRevRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { R = Sql.Func.Reverse(x.Txt) })
                    .Single()
                    .R;

                Assert.Equal("  ba", value);
                Assert.Equal(4, value.Length);
            });
        }

        /// <summary>
        /// <b>谓词里也能用</b>：<c>Where(x =&gt; Reverse(x.Txt) == "中cba")</c> 只命中第 1 行。
        /// <para>
        /// 若渲染被错当成「常量求值」或退化成别的形态，这里会命中 0 行或 2 行。
        /// 这条同时验证展开式在 <c>WHERE</c> 里合法（标量子查询）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_在Where里筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeRevRow>("c")
                    .Where(x => Sql.Func.Reverse(x.Txt) == "中cba")
                    .Count();

                Assert.Equal(1L, hits);
            });
        }

        /// <summary>
        /// <b>NULL 进 NULL 出</b>（五家一致）。
        /// <para>
        /// ★ 这条钉的是<b>展开式的基准情形</b>：Oracle 的 <c>LENGTH(NULL)</c> 是 NULL ⇒
        /// <c>CONNECT BY</c> 无行 ⇒ 聚合无行 ⇒ NULL；SQLite 的 <c>NULL &gt; 0</c> 为假 ⇒
        /// 递归停在非递归行 ⇒ 最后 <c>WHERE i = 0</c> 不成立 ⇒ NULL。
        /// 写错任一处都会给出 <c>''</c> 或直接抛。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_NULL进NULL出(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string value = db.From<SmokeRevRow>("c")
                    .Where(x => x.Id == 3)
                    .Select(x => new { R = Sql.Func.Reverse(x.Txt) })
                    .Single()
                    .R;

                Assert.Null(value);
            });
        }

        /// <summary>
        /// <b>空串</b>：四家都是 <c>''</c>。
        /// <para>
        /// ★ <b>Oracle 不参与</b>：它没有「空字符串」这个概念（<c>''</c> 就是 NULL，D185），
        /// 连种子都写不进去（<c>EmptyStringWriteGuard</c>，D186 会拦）。那条语义已由
        /// <c>Reverse_NULL进NULL出</c> 覆盖，这里不再重复造一个「假空串」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_空串(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;   // 见 summary：Oracle 无空串概念。
            }

            Run(engine, delegate(WaahDBLContext db)
            {
                string value = db.From<SmokeRevRow>("c")
                    .Where(x => x.Id == 4)
                    .Select(x => new { R = Sql.Func.Reverse(x.Txt) })
                    .Single()
                    .R;

                Assert.Equal(string.Empty, value);
            });
        }

        /// <summary>
        /// <b>非 BMP 字符（emoji）</b>：四家按字符反转会完整保留代理对，
        /// <b>SQL Server 会拆</b>（它按 UTF-16 码元倒排）。
        /// <para>
        /// ★ 这条是<b>刻意钉住差异</b>（D208 同一手法）：修不了的部分就写死在用例里，
        /// 谁哪天想「统一一下」先在这里看到代价。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Reverse_非BMP字符(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string value = db.From<SmokeRevRow>("c")
                    .Where(x => x.Id == 5)
                    .Select(x => new { R = Sql.Func.Reverse(x.Txt) })
                    .Single()
                    .R;

                if (engine == DbEngine.SqlServer)
                {
                    // 'a😀b' → 'b' + 两个孤立代理（各显示为 U+FFFD）+ 'a'
                    Assert.Equal("b\uFFFD\uFFFDa", value);
                }
                else
                {
                    Assert.Equal("b\U0001F600a", value);
                }
            });
        }

        // ─────────────── DDL ───────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    // nvarchar：REVERSE 逐 UTF-16 码元倒排，中文（BMP）不会被拆。
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [txt] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    // ★ 显式 utf8mb4：否则中文/emoji 种子会按库默认字符集存，字节/字符差异会混进来。
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `txt` varchar(50) NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"txt\" VARCHAR2(50))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"txt\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"txt\" varchar(50) NULL)";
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
