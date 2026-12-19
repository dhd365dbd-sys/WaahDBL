using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Window
{
    /// <summary>
    /// <b>window frame 类型的真库验证</b>：ROWS / RANGE（含偏移）/ GROUPS。
    /// <para>
    /// 渲染层已在 <c>WaahDBL.Dialect.Tests/41-WindowFrameRenderingTests</c> 验过（SQL 长什么样）；
    /// 这里验的是<b>跑出来的数字</b> —— 两者必须都过，因为"渲染对"和"结果对"是两件事，
    /// 而帧类型的全部风险恰恰在后者：三种帧的 SQL 只差一个关键字，结果却完全不同。
    /// </para>
    /// <para>
    /// <b>种子</b>见 <see cref="WindowScratch"/>：A(10,20,20,30)、B(5,5,5,40)、C(100)。
    /// 下面所有期望值都能手算，且<b>三种帧的期望值互不相同</b> —— 这是本文件的意义所在：
    /// <list type="table">
    /// <listheader><term>帧</term><description>组 A 四行的结果（ORDER BY amount）</description></listheader>
    /// <item><term><c>ROWS 1 PRECEDING</c></term><description>10 / 30 / 50 / 80（并列行各算一行，谁前谁后不确定）</description></item>
    /// <item><term><c>RANGE UNBOUNDED … CURRENT ROW</c></term><description>10 / 50 / 50 / 80（并列整组进帧）</description></item>
    /// <item><term><c>RANGE 1 PRECEDING</c></term><description>10 / 40 / 40 / 30（按值域 [v−1, v]）</description></item>
    /// <item><term><c>GROUPS 1 PRECEDING</c></term><description>10 / 50 / 50 / 70（按并列组）</description></item>
    /// </list>
    /// 所以"哪个都行"是错的：写错帧类型不会报错，只会让数字变。
    /// </para>
    /// </summary>
    [Collection(WindowScratch.CollectionName)]
    public class WindowFrameRealDbTests
    {
        // ───────────────────── ROWS：唯一五家全支持的帧 ─────────────────────

        /// <summary>
        /// <b><c>ROWS BETWEEN 1 PRECEDING AND CURRENT ROW</c>（按主键排序）</b>：滑动两行求和。
        /// <para>
        /// 排序键用<b>主键</b>而不是金额：ROWS 在并列值上的行序是<b>非确定</b>的
        /// （并列行谁在前由数据库决定），用金额排序会让这条用例时红时绿。
        /// 期望值：A 组 10/30/40/50、B 组 5/10/10/45、C 组 100。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ROWS帧_按行滑动两行求和(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Id,
                            Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.CurrentRow))
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(9, rows.Count);
                Assert.Equal(new[] { 10m, 30m, 40m, 50m, 5m, 10m, 10m, 45m, 100m },
                    rows.Select(r => r.S).ToArray());
            });
        }

        // ───────────────────── RANGE：无偏移（五家全支持） ─────────────────────

        /// <summary>
        /// <b><c>RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c></b>：累计，「并列值整组进帧」。
        /// <para>
        /// 这是 SQL 里<b>带 ORDER BY 时的默认帧</b>。它的独特之处：并列行拿到<b>同一个</b>累计值
        /// （A 组两个 20 都是 50），而 <c>ROWS</c> 会给它们不同的值（30 与 50）
        /// —— 这条断言就是两者不可互换的证据。
        /// </para>
        /// <para>期望：A 10/50/50/80、B 15/15/15/55、C 100。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void RANGE无偏移_累计把并列值整组纳入(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(new[] { 10m, 50m, 50m, 80m, 15m, 15m, 15m, 55m, 100m },
                    rows.Select(r => r.S).ToArray());

                // 并列行必须完全相等（这是 RANGE 与 ROWS 的分水岭）。
                Assert.Equal(rows.Single(r => r.Id == 2).S, rows.Single(r => r.Id == 3).S);
                Assert.Equal(rows.Single(r => r.Id == 5).S, rows.Single(r => r.Id == 7).S);
            });
        }

        // ───────────────────── RANGE + 偏移：SQL Server 不支持 ─────────────────────

        /// <summary>
        /// <b><c>RANGE BETWEEN 1 PRECEDING AND CURRENT ROW</c></b>：按<b>值域</b>取窗口（<c>[v−1, v]</c>）。
        /// <para>
        /// 期望：A 组 10/40/40/30（两个 20 的帧都是 {20,20}）、B 组 15/15/15/40
        /// （三个 5 的帧都是 {5,5,5}）、C 组 100。
        /// 注意 A 组最后一行（30）反而比前面小 —— 它只覆盖 <c>[29,30]</c>，不含 20 ——
        /// 这个"非单调"正是 RANGE 偏移与累计的差别，也是它最容易写错的地方。
        /// </para>
        /// <para>
        /// <b>SQL Server 不在此列</b>：它只允许 UNBOUNDED / CURRENT ROW 的 RANGE，
        /// 构造查询时就会抛（<see cref="NotSupportedException"/>），根本到不了数据库。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void RANGE帧带偏移_按值域取窗口(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                if (!db.Dialect.Capabilities.SupportsWindowRangeFrameOffset)
                {
                    // 不支持 ⇒ 构建期否决（不是运行期报 SQL 语法错）。
                    Assert.Throws<NotSupportedException>(delegate
                    {
                        db.From<SmokeWinRow>("w")
                            .Select(x => new
                            {
                                x.Id,
                                S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                                    Sql.Frame.Range.Preceding(1).To(Sql.Frame.Range.CurrentRow))
                            })
                            .ToRendered();
                    });

                    return;
                }

                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                            Sql.Frame.Range.Preceding(1).To(Sql.Frame.Range.CurrentRow))
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(new[] { 10m, 40m, 40m, 30m, 15m, 15m, 15m, 40m, 100m },
                    rows.Select(r => r.S).ToArray());
            });
        }

        // ───────────────────── GROUPS：只有 PG / Oracle / SQLite ─────────────────────

        /// <summary>
        /// <b><c>GROUPS BETWEEN 1 PRECEDING AND CURRENT ROW</c></b>：按<b>并列组</b>偏移。
        /// <para>
        /// 与 <c>RANGE 1 PRECEDING</c> 的区别：RANGE 按"值的差"取，GROUPS 按"组的个数"取。
        /// A 组的 30 这一行：RANGE 只取 <c>[29,30]</c> = 30，而 GROUPS 取「上一个组 + 当前组」
        /// = <c>{20,20} + {30}</c> = <b>70</b>。同一行差 40，但 SQL 都合法 —— 这正是必须真跑的原因。
        /// </para>
        /// <para>期望：A 10/50/50/70、B 15/15/15/55、C 100。</para>
        /// <para>SQL Server / MySQL 不支持：构造期抛 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void GROUPS帧_按并列组偏移(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                if (!db.Dialect.Capabilities.SupportsWindowGroupsFrame)
                {
                    Assert.Throws<NotSupportedException>(delegate
                    {
                        db.From<SmokeWinRow>("w")
                            .Select(x => new
                            {
                                x.Id,
                                S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                                    Sql.Frame.Groups.Preceding(1).To(Sql.Frame.Groups.CurrentRow))
                            })
                            .ToRendered();
                    });

                    return;
                }

                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                            Sql.Frame.Groups.Preceding(1).To(Sql.Frame.Groups.CurrentRow))
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(new[] { 10m, 50m, 50m, 70m, 15m, 15m, 15m, 55m, 100m },
                    rows.Select(r => r.S).ToArray());
            });
        }

        // ───────────────────── EXCLUDE：PG / Oracle / SQLite ─────────────────────

        /// <summary>
        /// <b><c>EXCLUDE CURRENT ROW</c>：把当前行从帧里挖掉</b>（"不含自己"的移动窗口）。
        /// <para>
        /// 帧取 <c>ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING</c>，再挖掉当前行 ⇒
        /// 每个中间行算的是「前一行 + 后一行」，而不是常见的「前一行 + 自己」。
        /// </para>
        /// <para>
        /// 期望（按 id 1..8，C 组被 WHERE 排除）：
        /// A 20/30/50/20、B 5/10/45/5 —— 手算：id2 两侧是 10 与 20（挖掉自己那个 20）= 30。
        /// 若实现把 EXCLUDE 丢了，id2 会变成 50（10+20+20）—— 数字差 20，且不报错。
        /// </para>
        /// <para>C 组被排除是刻意的：它只有一行，挖掉当前行后帧为空，SUM 会得 NULL（不是 0）。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 帧排除_去掉当前行(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                if (!db.Dialect.Capabilities.SupportsWindowFrameExclude)
                {
                    Assert.Throws<NotSupportedException>(delegate
                    {
                        db.From<SmokeWinRow>("w")
                            .Where(x => x.Grp != "C")
                            .Select(x => new
                            {
                                x.Id,
                                S = Sql.Window.Sum(x.Amount, x.Grp, x.Id,
                                    Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.Following(1))
                                        .ExcludeCurrentRow())
                            })
                            .ToRendered();
                    });

                    return;
                }

                var rows = db.From<SmokeWinRow>("w")
                    .Where(x => x.Grp != "C")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Id,
                            Sql.Frame.Rows.Preceding(1).To(Sql.Frame.Rows.Following(1)).ExcludeCurrentRow())
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(8, rows.Count);
                Assert.Equal(new[] { 20m, 30m, 50m, 20m, 5m, 10m, 45m, 5m },
                    rows.Select(r => r.S).ToArray());
            });
        }

        /// <summary>
        /// <b><c>EXCLUDE GROUP</c> 与 <c>EXCLUDE TIES</c> 的唯一区别：当前行留不留</b>。
        /// <para>
        /// 用 <c>COUNT(*)</c> 而不是 SUM：COUNT 在空帧上得 0，SUM 得 NULL —— 用 COUNT 才能
        /// 一路断言到"挖空了"这种情形（A 组 10 那一行被 GROUP 挖空，计数应为 0）。
        /// </para>
        /// <para>
        /// 期望（按 id 1..9，帧 = <c>RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c>）：
        /// <list type="bullet">
        /// <item>GROUP：0/1/1/3、0/0/0/3、0 —— 当前行<b>和</b>并列行一起去掉；</item>
        /// <item>TIES：1/2/2/4、1/1/1/4、1 —— 只去掉并列行，<b>自己保留</b>。</item>
        /// </list>
        /// 在 A 组的两个 20 上二者差 1（同组并列吃掉一行），这就是全部区别。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 帧排除_GROUP与TIES的区别(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                if (!db.Dialect.Capabilities.SupportsWindowFrameExclude)
                {
                    Assert.Throws<NotSupportedException>(delegate
                    {
                        db.From<SmokeWinRow>("w")
                            .Select(x => new
                            {
                                x.Id,
                                C = Sql.Window.Count(x.Grp, x.Amount,
                                    Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow)
                                        .ExcludeGroup())
                            })
                            .ToRendered();
                    });

                    return;
                }

                var byGroup = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        C = Sql.Window.Count(x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow).ExcludeGroup())
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                var byTies = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        C = Sql.Window.Count(x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow).ExcludeTies())
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(new long[] { 0, 1, 1, 3, 0, 0, 0, 3, 0 },
                    byGroup.Select(r => r.C).ToArray());
                Assert.Equal(new long[] { 1, 2, 2, 4, 1, 1, 1, 4, 1 },
                    byTies.Select(r => r.C).ToArray());

                // ★ 两个数组必须逐位不同（除… 其实每一位都不同）——防"两个方法渲染成同一个"。
                Assert.NotEqual(
                    string.Join(",", byGroup.Select(r => r.C)),
                    string.Join(",", byTies.Select(r => r.C)));
            });
        }

        /// <summary>
        /// <b><c>EXCLUDE NO OTHERS</c> 与「不写 EXCLUDE」结果必须完全一致</b>（语义空操作）。
        /// <para>
        /// 这条是<b>自洽性</b>检查，不依赖手算期望值：同一帧写两遍、只差 NO OTHERS，
        /// 结果数组必须逐位相等。它同时钉住两件事：
        /// ① NO OTHERS 没有被误实现成某种"真排除"；② 它不会被渲染成空串以外的怪东西。
        /// </para>
        /// <para>注意：说它"空操作"只是<b>语义</b>层面 —— 语法仍是方言专有，SS/MySQL 照样拒绝。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 帧排除_NO_OTHERS_等价于不写(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                if (!db.Dialect.Capabilities.SupportsWindowFrameExclude)
                {
                    return;   // 构建期门禁已在别的用例覆盖，这里只验三家支持的语义。
                }

                var plain = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        C = Sql.Window.Count(x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                var noOthers = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        C = Sql.Window.Count(x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow).ExcludeNoOthers())
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(9, plain.Count);
                Assert.Equal(
                    string.Join(",", plain.Select(r => r.C)),
                    string.Join(",", noOthers.Select(r => r.C)));

                // 顺带钉住"默认帧"的计数：并列整组进帧 —— A 的两个 20 都算 3 行
                // （10 + 两个 20），B 的三个 5 都算 3 行。这里手算过一次：
                // 一开始写成 2/2，实测立刻红（Expected [1,2,2,…] Actual [1,3,3,…]）。
                Assert.Equal(new long[] { 1, 3, 3, 4, 3, 3, 3, 4, 1 },
                    plain.Select(r => r.C).ToArray());
            });
        }

        // ───────────────────── 对照：同一份数据、不同帧，结果必须不同 ─────────────────────

        /// <summary>
        /// <b>ROWS 与 RANGE 在同一份数据上给出不同结果</b>（用并列行做判据）。
        /// <para>
        /// 这一条不是"再验一遍正确性"，而是钉住<b>"不许降级"的物理依据</b>：
        /// A 组的两个 20，<c>ROWS UNBOUNDED … CURRENT ROW</c> 给出<b>两个不同值</b>（30 与 50，
        /// 取决于并列行的物理顺序），<c>RANGE</c> 同款给出<b>同一个值</b>（50）。
        /// 若哪天有人把 RANGE 偷偷渲染成 ROWS，数字会从 50 变 30/50 —— 而且不报错。
        /// </para>
        /// <para>
        /// 断言方式：ROWS 那对并列行取<b>集合</b>{30, 50}（顺序不确定，不能按 id 断言）；
        /// RANGE 那对必须严格相等且为 50。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ROWS与RANGE在并列值上结果不同(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var byRows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                            Sql.Frame.Rows.UnboundedPreceding.To(Sql.Frame.Rows.CurrentRow))
                    })
                    .ToList();

                var byRange = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        S = Sql.Window.Sum(x.Amount, x.Grp, x.Amount,
                            Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow))
                    })
                    .ToList();

                // A 组并列的两个 20（id 2 / 3）。
                decimal[] rowsTie = byRows.Where(r => r.Id == 2 || r.Id == 3)
                    .Select(r => r.S).OrderBy(v => v).ToArray();
                decimal[] rangeTie = byRange.Where(r => r.Id == 2 || r.Id == 3)
                    .Select(r => r.S).OrderBy(v => v).ToArray();

                // ROWS：并列行拿到不同值（10+20=30 与 30+20=50，谁先谁后由库决定）。
                Assert.Equal(new[] { 30m, 50m }, rowsTie);

                // RANGE：并列行拿到同一个值（10 + 20 + 20 = 50）。
                Assert.Equal(new[] { 50m, 50m }, rangeTie);

                // 两者的"最大值"也不同：ROWS 的并列行里最大 50、最小 30，RANGE 两个都是 50。
                Assert.NotEqual(rowsTie[0], rangeTie[0]);
            });
        }
    }
}
