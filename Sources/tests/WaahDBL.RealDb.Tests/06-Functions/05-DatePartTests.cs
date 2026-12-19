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
    /// 日期分量真库用例用的表：<c>waahdbltest.smoke_dt</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_dt</c>）。
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀会被数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_dt", Schema = RealDbTargets.TestSchema)]
    public class SmokeDateRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测时间列（两个不同的年/月/日，且**日 < 13** 以免被误读成月日混淆）。</summary>
        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// <b><c>x.CreatedAt.Year / .Month / .Day</c> 自动翻译成各家的日期分量函数</b>（V81f）。
    /// <para>
    /// <b>为什么必须真库跑</b>：文本层只能证明「出的是 YEAR()/EXTRACT()」。这一层证明数据库认，
    /// 而且顺带盖住一条<b>只会在 SQLite 上出现的静默错误</b>：
    /// <c>strftime</c> 返回的是 <b>TEXT</b>，而 SQLite 的比较规则「整数恒小于文本」会让
    /// <c>strftime('%Y',dt) = 2026</c> <b>永远为假</b> —— 查询静默返回 0 行、不报错。
    /// 本库因此给 SQLite 的 <c>DatePart</c> 套了 <c>CAST(… AS INTEGER)</c>（真库实测：
    /// 不带 CAST 是 0 行，带 CAST 才对）。旧的真库日期用例只用 AdventureWorks（SQLite 没有业务库），
    /// 从来没在 SQLite 上跑过，所以这个坑一直没被发现。
    /// </para>
    /// </summary>
    public class DatePartRealDbTests
    {
        private const string TableName = "smoke_dt";

        private static readonly DateTime First = new DateTime(2026, 3, 15, 10, 20, 30, DateTimeKind.Unspecified);
        private static readonly DateTime Second = new DateTime(2025, 12, 31, 23, 59, 59, DateTimeKind.Unspecified);

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeDateRow>().Values(new List<SmokeDateRow>
                    {
                        new SmokeDateRow { Id = 1, CreatedAt = First },
                        new SmokeDateRow { Id = 2, CreatedAt = Second }
                    }).Execute();

                    Assert.Equal(2L, db.From<SmokeDateRow>("c").Count());

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>年 / 月 / 日都返回正确整数</b>（同时验证时间列真的存进了库、时区没漂）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_年月日都正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeDateRow>("c")
                    .Select(x => new { x.Id, Y = x.CreatedAt.Year, M = x.CreatedAt.Month, D = x.CreatedAt.Day })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal(new[] { 2026, 2025 }, rows.Select(r => r.Y).ToArray());
                Assert.Equal(new[] { 3, 12 }, rows.Select(r => r.M).ToArray());
                Assert.Equal(new[] { 15, 31 }, rows.Select(r => r.D).ToArray());
            });
        }

        /// <summary>
        /// <b>时 / 分 / 秒都返回正确整数</b>（D138）—— 与 C# 侧 <c>DateTime.Hour/Minute/Second</c> 逐行对齐。
        /// <para>
        /// <b>为什么必须真库跑</b>：这六个分量里，时/分/秒是最容易被方言细节坑到的一组 ——
        /// <c>DATEPART(second, …)</c> 是 0-59（毫秒单独取）、<c>strftime('%S')</c> 返回 <b>TEXT</b>（要 CAST）、
        /// <c>EXTRACT(SECOND FROM …)</c> 在带小数秒时会给小数。文本断言看不见这些，只有读回值才能证明
        /// 「六家给的都是 0-23 / 0-59 / 0-59 的整数」。
        /// </para>
        /// <para>
        /// 种子时间刻意取 <c>10:20:30</c> 与 <c>23:59:59</c>：一个不越界、一个正好顶到各分量的上界
        /// （23 / 59 / 59），实现里若有 1-24 / 1-60 的偏移会立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_时分秒都正确(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeDateRow>("c")
                    .Select(x => new
                    {
                        x.Id,
                        H = x.CreatedAt.Hour,
                        Mi = x.CreatedAt.Minute,
                        S = x.CreatedAt.Second
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal(new[] { First.Hour, Second.Hour }, rows.Select(r => r.H).ToArray());
                Assert.Equal(new[] { First.Minute, Second.Minute }, rows.Select(r => r.Mi).ToArray());
                Assert.Equal(new[] { First.Second, Second.Second }, rows.Select(r => r.S).ToArray());

                // 明文钉住：10:20:30 / 23:59:59（不只看「与 C# 相等」——两边一起错时那条会漏）。
                Assert.Equal(new[] { 10, 23 }, rows.Select(r => r.H).ToArray());
                Assert.Equal(new[] { 20, 59 }, rows.Select(r => r.Mi).ToArray());
                Assert.Equal(new[] { 30, 59 }, rows.Select(r => r.S).ToArray());
            });
        }

        /// <summary>
        /// <b>WHERE 里按时/分/秒筛选</b>：SQLite 上 <c>strftime</c> 返回 TEXT，
        /// 不带 <c>CAST</c> 会让 <c>= 10</c> 恒假、<b>静默 0 行</b>（V81f 已修，这里守住回退）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_在Where里按时分秒筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(1L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Hour == 10).Count());
                Assert.Equal(1L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Hour == 23).Count());
                Assert.Equal(1L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Minute == 20).Count());
                Assert.Equal(1L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Second == 59).Count());

                // 不存在的时/分/秒必须是 0（防「恒假所以恰好为 0」：上面四条已证明真值能命中）。
                Assert.Equal(0L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Hour == 5).Count());
                Assert.Equal(0L, db.From<SmokeDateRow>("c").Where(x => x.CreatedAt.Second == 1).Count());

                // 组合：23 点 + 59 分 唯一命中第二行。
                int[] ids = db.From<SmokeDateRow>("c")
                    .Where(x => x.CreatedAt.Hour == 23 && x.CreatedAt.Minute == 59)
                    .Select(x => x.Id).ToList().ToArray();
                Assert.Equal(new[] { 2 }, ids);
            });
        }

        /// <summary>
        /// <b>WHERE 里按年筛选</b>：这条对 SQLite 尤其关键 —— 若 <c>DatePart</c> 返回 TEXT，
        /// 比较恒假、会<b>静默返回 0 行</b>（不报错）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_在Where里按年筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(1L, db.From<SmokeDateRow>("c")
                    .Where(x => x.CreatedAt.Year == 2026)
                    .Count());

                Assert.Equal(1L, db.From<SmokeDateRow>("c")
                    .Where(x => x.CreatedAt.Year == 2025)
                    .Count());

                // 不存在的年份必须是 0（而不是「因为类型不匹配恒假」而恰好为 0 ——
                // 上面两条已经证明了真值能命中，这条只防越界）。
                Assert.Equal(0L, db.From<SmokeDateRow>("c")
                    .Where(x => x.CreatedAt.Year == 1999)
                    .Count());
            });
        }

        /// <summary>
        /// <b>月 + 日组合筛选</b>：<c>Month == 12 &amp;&amp; Day == 31</c> 唯一命中第二行。
        /// <para>
        /// 故意选 12/31 与 3/15：一个「日 &gt; 12」一个「日 &lt; 13」，可防止实现把日月弄反
        /// （弄反后 3/15 会变成 15 月 —— 语法或结果立刻不对）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_月日组合筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int[] ids = db.From<SmokeDateRow>("c")
                    .Where(x => x.CreatedAt.Month == 12 && x.CreatedAt.Day == 31)
                    .Select(x => x.Id)
                    .ToList()
                    .ToArray();

                Assert.Equal(new[] { 2 }, ids);

                // 与 C# 侧算出来的值对齐（防「SQL 算的一套、C# 算的另一套」）
                Assert.Equal(First.Year, db.From<SmokeDateRow>("c").Where(x => x.Id == 1)
                    .Select(x => x.CreatedAt.Year).Single());
                Assert.Equal(Second.Month, db.From<SmokeDateRow>("c").Where(x => x.Id == 2)
                    .Select(x => x.CreatedAt.Month).Single());
            });
        }

        /// <summary>
        /// <b>毫秒不为零时，<c>.Second</c> 仍是整数秒</b>（D138 的 <c>FLOOR</c> 就是为这个）。
        /// <para>
        /// 不给 <c>FLOOR</c> 时：PG 的 <c>EXTRACT(SECOND FROM …30.750)</c> 返回 <c>30.75</c>，
        /// 物化成 <c>int</c> 会四舍五入成 <b>31</b>，而 C# 的 <c>DateTime.Second</c> 是 <b>30</b> ——
        /// 静默差 1，正是最难查的那类。Oracle 同理（<c>EXTRACT(SECOND FROM TIMESTAMP)</c> 带小数）。
        /// </para>
        /// <para>
        /// 存储层的差异要说清（实测）：
        /// <list type="bullet">
        /// <item><b>MySQL 的 <c>datetime</c>（无 fsp）在<b>写入时四舍五入</b></b>：<c>40.750</c> 存成 <b>41</b>
        /// —— 所以 MySQL 的期望值是 41，这也是本组唯一按方言分支的断言；</item>
        /// <item>Oracle 的 <c>DATE</c> 不保存小数秒、且是<b>截断</b>（<c>40.750</c> → 40）；</item>
        /// <item>PG / SQL Server（datetime2）/ SQLite（TEXT 存原文）保留毫秒，
        /// 会因缺 <c>FLOOR</c> 而在<b>读取侧</b>四舍五入成 41 —— 缺 FLOOR 时这几家会红。</item>
        /// </list>
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 日期分量_秒带毫秒时仍是整数秒(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                // 秒用 40（不与种子的 30/59 撞），这样「Second == 40」的计数才是干净的 1。
                DateTime withFraction = new DateTime(2026, 3, 15, 10, 20, 40, 750, DateTimeKind.Unspecified);

                // 期望值先落到局部变量：直接写进 lambda 会被当成可翻译表达式
                // （枚举比较 + 三元在 SQL 里没有对应，翻译器会正确地否决）。
                int expectedSecond = engine == DbEngine.MySql ? 41 : 40;
                db.InsertInto<SmokeDateRow>().Values(new List<SmokeDateRow>
                {
                    new SmokeDateRow { Id = 3, CreatedAt = withFraction }
                }).Execute();

                try
                {
                    int second = db.From<SmokeDateRow>("c").Where(x => x.Id == 3)
                        .Select(x => x.CreatedAt.Second).Single();

                    // 40（截断），不是 41（四舍五入）、也不是 40.75；
                    // MySQL 例外 —— 它在写库时就把 40.750 存成了 41（见注释）。
                    Assert.Equal(expectedSecond, second);

                    // 小时/分不受小数影响，一并钉住。
                    Assert.Equal(10, db.From<SmokeDateRow>("c").Where(x => x.Id == 3)
                        .Select(x => x.CreatedAt.Hour).Single());
                    Assert.Equal(20, db.From<SmokeDateRow>("c").Where(x => x.Id == 3)
                        .Select(x => x.CreatedAt.Minute).Single());

                    // 顺便证明「带毫秒的行也能被 Second 精确匹配到」（条件筛选同样走整数）。
                    Assert.Equal(1L, db.From<SmokeDateRow>("c")
                        .Where(x => x.CreatedAt.Second == expectedSecond).Count());
                }
                finally
                {
                    db.Delete<SmokeDateRow>().Where(x => x.Id == 3).Execute();
                }
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [created_at] datetime2 NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `created_at` datetime NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"created_at\" DATE NOT NULL)";

                case DbEngine.Sqlite:
                    // SQLite 无日期类型：时间以 TEXT 存（见 Integration 的类型往返用例）
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"created_at\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"created_at\" timestamp NOT NULL)";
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
