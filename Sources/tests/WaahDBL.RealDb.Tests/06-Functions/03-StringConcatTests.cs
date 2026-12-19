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
    /// 拼接真库用例用的表：<c>waahdbltest.smoke_concat</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_concat</c>）。
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀会被数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_concat", Schema = RealDbTargets.TestSchema)]
    public class SmokeConcatRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>批号（拼接的左操作数）。</summary>
        [Column(Name = "lot_no", Length = 20)]
        public string LotNo { get; set; }

        /// <summary>条码（拼接的右操作数；<b>第 2 行为 NULL</b>，用来钉 NULL 口径）。</summary>
        [Column(Name = "barcode", Length = 20)]
        public string Barcode { get; set; }
    }

    /// <summary>
    /// <b>C# 的 <c>+</c> 拼接在五家真库上都拿到正确字符串</b>（V81 / P0）。
    /// <para>
    /// <b>修前的事实</b>（用户实测 <c>db.From&lt;PpLotDetail&gt;("o").Select(x =&gt; new { K = x.LotNo + "-" + x.Barcode })</c>）：
    /// 渲染出的是 <c>[o].[lot_no] + @p0 + [o].[Barcode]</c> —— SQL 的 <c>+</c> 是<b>数值加法</b>，于是
    /// SQL Server 恰好对（它把 <c>+</c> 也当拼接），PostgreSQL 报
    /// <c>42883: operator does not exist: text + unknown</c>、Oracle 报 <c>ORA-01722</c>，
    /// 而 <b>MySQL / SQLite 静默算出 0</b>（不报错、结果错）—— 全库唯一一处会静默产出错误结果的路径。
    /// </para>
    /// <para>
    /// <b>为什么必须在真库跑</b>：文本层只能证明「出的是 CONCAT」，证明不了「数据库认」。
    /// 这一层断言的是<b>读回来的字符串值</b>；文本差异（<c>CONCAT</c> vs <c>||</c>）由
    /// <c>WaahDBL.Dialect.Tests</c> 的五方言金样覆盖。
    /// </para>
    /// <para>
    /// <b>种子</b>：
    /// <code>
    /// id=1  lot_no='L001'  barcode='B9'
    /// id=2  lot_no='L002'  barcode=NULL     ← 专门用来钉 NULL 口径（见 拼接_含NULL列）
    /// </code>
    /// </para>
    /// </summary>
    public class StringConcatRealDbTests
    {
        private const string TableName = "smoke_concat";

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeConcatRow>().Values(new List<SmokeConcatRow>
                    {
                        new SmokeConcatRow { Id = 1, LotNo = "L001", Barcode = "B9" },
                        new SmokeConcatRow { Id = 2, LotNo = "L002", Barcode = null }
                    }).Execute();

                    // 前置确认：种子进对了（后面所有断言都建立在这 2 行上）。
                    Assert.Equal(2L, db.From<SmokeConcatRow>("c").Count());

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        // ───────────────────── 加号拼接 ─────────────────────

        /// <summary>
        /// <b>用户报的那条原始形态</b>：<c>x.LotNo + "-" + x.Barcode</c>。
        /// <para>
        /// 修前：MySQL / SQLite 得 <c>"0"</c>（数值加法把两个字符串当 0 相加），PG / Oracle 直接抛。
        /// 修后：五家都得 <c>"L001-B9"</c>。这一条就是那个 P0 缺陷的回归守卫。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_加号写法_五库都返回正确字符串(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new { K = x.LotNo + "-" + x.Barcode })
                    .Single();

                Assert.Equal("L001-B9", row.K);
            });
        }

        /// <summary>
        /// <b><c>+</c> 与 <c>Sql.Func.Concat</c> 的值完全一致</b> —— 「库自带的正确写法」与
        /// 「C# 运算符」在翻译期被收口到同一处，所以连读回来的值都不该有差别。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_加号与Concat函数值一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var viaOperator = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new { K = x.LotNo + "/" + x.Barcode })
                    .Single();

                var viaFunction = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new { K = Sql.Func.Concat(Sql.Func.Concat(x.LotNo, "/"), x.Barcode) })
                    .Single();

                Assert.Equal("L001/B9", viaOperator.K);
                Assert.Equal(viaFunction.K, viaOperator.K);
            });
        }

        /// <summary>
        /// <b>字符串 + 数字</b>：C# 里走 <c>String.Concat(object, object)</c>（数字装箱后 ToString），
        /// 语义仍是拼接 ⇒ 必须译成 CONCAT 而不是数值加法。
        /// <para>
        /// 这条在五家都要成立，顺带证明 <c>CONCAT</c> 的隐式转字符串在五家行为一致
        /// （Oracle 的 <c>CONCAT(NUMBER, VARCHAR2)</c> 会走隐式转换）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_字符串加数字_数字被转成文本(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new { K = x.Id + "-" + x.LotNo })
                    .Single();

                Assert.Equal("1-L001", row.K);
            });
        }

        /// <summary>
        /// <b>拼接出现在 WHERE 里</b>：筛选条件用拼接结果比较，必须筛出正确的那一行
        /// （若拼接退化成数值加法，条件变成 <c>0 = 0</c> 之类，会筛出 2 行 —— 静默多取）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_在Where里筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeConcatRow>("c")
                    .Where(x => x.LotNo + "-" + x.LotNo == "L002-L002")
                    .Count();

                Assert.Equal(1L, hits);

                // 反向确认：拼错的串一条都不该命中（防「条件被静默削弱成恒真」）。
                Assert.Equal(0L, db.From<SmokeConcatRow>("c")
                    .Where(x => x.LotNo + "-" + x.LotNo == "L002")
                    .Count());
            });
        }

        // ───────────────────── NULL 口径（D139 起五家统一） ─────────────────────

        /// <summary>
        /// <b>拼接遇到 NULL —— 五家统一「NULL 当空串」</b>，与 C# 的 <c>null + "x"</c> 得 <c>"x"</c> 一致。
        /// <para>
        /// <b>修 D139 之前这里是方言分裂</b>（真库实测）：SQL Server / PostgreSQL / Oracle 的
        /// <c>CONCAT</c> 忽略 NULL ⇒ <c>"L002-"</c>；<b>MySQL 的 <c>CONCAT</c> 与 SQLite 的 <c>||</c>
        /// 遇 NULL 返回 NULL</b> ⇒ <c>null</c>。同一句 C# 换库就变 NULL，是典型静默错值。
        /// </para>
        /// <para>
        /// 现在的落法：MySQL 改 <c>CONCAT_WS('', …)</c>（跳过 NULL 参数）、SQLite 每个操作数裹
        /// <c>IFNULL(x, '')</c>；SS / PG / Oracle 的 <c>CONCAT</c> 本身就满足，产物不变。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_含NULL列_五家都当空串(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { K = x.LotNo + "-" + x.Barcode })
                    .Single();

                // 五家同一个答案（这就是 C# 的 `"L002" + "-" + null`）。
                Assert.Equal("L002-", row.K);

                // 与 C# 侧算出来的值逐字比对（防「SQL 与 C# 各自一套」）。
                string expected = "L002" + "-" + (string)null;
                Assert.Equal(expected, row.K);
            });
        }

        /// <summary>
        /// <b>函数形态也一样</b>：<c>Sql.Func.Concat</c> 与 <c>+</c> 收口同一个 <c>SqlFunction.Concat</c>，
        /// 两条路的 NULL 口径必须一致（不存在「运算符一套、函数另一套」）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_Concat函数含NULL也是空串(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { K = Sql.Func.Concat(x.LotNo, x.Barcode) })
                    .Single();

                Assert.Equal("L002", row.K);
            });
        }

        /// <summary>
        /// <b>跨库统一成「NULL 当空串」的正规写法</b>：<c>Coalesce</c> 包一层之后五家都该得
        /// <c>"L002-"</c> —— 这才是「与 C# 的 <c>null + "x"</c> 等价」的形态。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 拼接_包Coalesce后五库都是空串语义(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeConcatRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { K = x.LotNo + "-" + Sql.Func.Coalesce(x.Barcode, string.Empty) })
                    .Single();

                Assert.Equal("L002-", row.K);
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [lot_no] nvarchar(20) NULL, [barcode] nvarchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `lot_no` varchar(20) NULL, `barcode` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"lot_no\" VARCHAR2(20), \"barcode\" VARCHAR2(20))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"lot_no\" TEXT NULL, \"barcode\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"lot_no\" varchar(20) NULL, \"barcode\" varchar(20) NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        // ORA-00942 = 表不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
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
                        // PG：schema 是 waahdbltest；SQLite：折叠成 waahdbltest_ 前缀（无 schema 概念）
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }
    }
}
