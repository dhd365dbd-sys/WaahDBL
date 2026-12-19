using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Window
{
    /// <summary>
    /// 窗口函数真库测试用的表：<c>waahdbltest.smoke_win</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_win</c>）。
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀就会把它数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_win", Schema = RealDbTargets.TestSchema)]
    public class SmokeWinRow
    {
        /// <summary>主键（种子用它固定排序，避免并列值让窗口结果不确定）。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>分区键（三组：A / B / C）。<c>grp</c> 刻意避开保留字 <c>group</c>。</summary>
        [Column(Name = "grp", Length = 20)]
        public string Grp { get; set; }

        /// <summary>被聚合/排序的度量值（组内<b>故意有并列</b>：A 的 20/20、B 的 5/5/5）。</summary>
        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// 「每组前 N 条」的派生表行类型：<b>没有 <c>[Table]</c></b>，
    /// 因为它的数据来自 <c>WithSubQuery</c> 填充的派生表，库里并不存在这张表。
    /// </summary>
    public class SmokeWinRanked
    {
        /// <summary>主键。</summary>
        public int Id { get; set; }

        /// <summary>分区键。</summary>
        public string Grp { get; set; }

        /// <summary>度量值。</summary>
        public decimal Amount { get; set; }

        /// <summary>组内编号（窗口函数产出）。</summary>
        public long Rn { get; set; }
    }

    /// <summary>
    /// <b>窗口函数的真库验证</b>：SUM / AVG / COUNT / MIN / MAX 的 OVER (PARTITION BY)，
    /// 以及 ROW_NUMBER / RANK / DENSE_RANK / NTILE。
    /// <para>
    /// <b>为什么必须补这一层</b>：此前窗口只测了「渲染出来的 SQL 长什么样」（Core 20 条 + 方言金样 5 条），
    /// <b>一句都没在真库跑过</b>。而「渲染对 ≠ 真跑过」—— 窗口恰恰是方言差异重灾区
    /// （MySQL 8.0 才有窗口、SQLite 3.28 才有、Oracle 的派生表别名不能带 AS）。
    /// </para>
    /// <para>
    /// <b>种子设计（每一条断言都靠它才有意义）</b>：
    /// <code>
    /// 组 A：10, 20, 20, 30     合计 80，均值 20，最小 10，最大 30，4 行
    /// 组 B： 5,  5,  5, 40     合计 55，均值 13.75，最小 5，最大 40，4 行
    /// 组 C：100                合计 100，均值 100，最小 100，最大 100，1 行
    /// </code>
    /// 组 A 的 20/20 与组 B 的 5/5/5 是<b>刻意造的并列</b>：
    /// 没有并列，<c>RANK</c> 与 <c>DENSE_RANK</c> 的结果完全相同，那条用例等于没测。
    /// </para>
    /// </summary>
    [Collection(WindowScratch.CollectionName)]
    public class WindowFunctionRealDbTests
    {
        // ───────────────────── 聚合窗口 ─────────────────────

        /// <summary>
        /// <b>SUM() OVER (PARTITION BY)</b>：每行都拿到<b>所属组</b>的合计（不是累计）。
        /// <para>
        /// 这里给 <c>orderBy</c> 传 null 是刻意的：一旦带 ORDER BY，默认帧会变成
        /// <c>RANGE UNBOUNDED PRECEDING … CURRENT ROW</c>，那时 SUM 是<b>累计和</b>（10/30/50/80）。
        /// 两种语义差一整条用例，别混。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合窗口_SUM_分区合计(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new { x.Id, x.Grp, Total = Sql.Window.Sum(x.Amount, x.Grp, null) })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(9, rows.Count);

                // 逐行钉值：A 组 4 行都是 80、B 组 4 行都是 55、C 组 1 行 100。
                // ⚠️ 金额单独比数值：decimal 拼成字符串会带 "80.000000" 的尾巴（踩过两次了）。
                Assert.Equal("A,A,A,A,B,B,B,B,C", string.Join(",", rows.Select(r => r.Grp)));
                Assert.Equal(new[] { 80m, 80m, 80m, 80m, 55m, 55m, 55m, 55m, 100m },
                    rows.Select(r => r.Total).ToArray());
            });
        }

        /// <summary>
        /// <b>AVG() OVER (PARTITION BY)</b>：组均值。
        /// <para>
        /// 组 B 的 13.75 是故意挑的：它必须保留小数 —— 若某方言按整数除法算，
        /// 会得到 13，这条立刻红（这正是 <c>Sql.Window.Avg</c> 返回 <c>decimal</c> 而非 <c>TCol</c> 的原因）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合窗口_AVG_分区均值(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                // ★ 过滤写在 Select 之前：WHERE 在窗口函数之前求值，所以 B 组的均值仍是 55/4。
                //   （写成 Select(...).Where(...) 是另一回事 —— 那是对结果集过滤。）
                var b = db.From<SmokeWinRow>("w")
                    .Where(x => x.Grp == "B")
                    .Select(x => new { x.Id, Avg = Sql.Window.Avg(x.Amount, x.Grp, null) })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(4, b.Count);
                Assert.All(b, r => Assert.Equal(13.75m, r.Avg));

                // 整值组也要验：20 / 100（防止某方言把 decimal 均值写成 20.0000000001 这类）。
                var a = db.From<SmokeWinRow>("w")
                    .Where(x => x.Grp == "A")
                    .Select(x => new { x.Id, Avg = Sql.Window.Avg(x.Amount, x.Grp, null) })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(4, a.Count);
                Assert.All(a, r => Assert.Equal(20m, r.Avg));
            });
        }

        /// <summary>
        /// <b>COUNT(*) OVER (PARTITION BY)</b>：组行数。
        /// <para>
        /// <c>Sql.Window.Count</c> 没有「列」参数（它就是 <c>COUNT(*)</c>），所以用 <c>COUNT(*)</c>
        /// 而非 <c>COUNT(grp)</c> —— 后者在 NULL 上会少算，是另一件事。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合窗口_COUNT_分区计数(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new { x.Id, x.Grp, Cnt = Sql.Window.Count(x.Grp, null) })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                // C 组只有 1 行 —— 只验 A/B 的话，把 COUNT(*) 误写成「总行数」也能过。
                Assert.Equal("4,4,4,4,4,4,4,4,1", string.Join(",", rows.Select(r => r.Cnt)));
            });
        }

        /// <summary>
        /// <b>MIN() / MAX() OVER (PARTITION BY)</b>：组内最值（两列一次验完）。
        /// <para>
        /// 断言按组分类钉住：只验某一行会让「把 MIN 与 MAX 写反」这类错误漏网。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 聚合窗口_MIN_MAX_分区最值(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        x.Grp,
                        Lo = Sql.Window.Min(x.Amount, x.Grp, null),
                        Hi = Sql.Window.Max(x.Amount, x.Grp, null)
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                // A(10..30) / B(5..40) / C(100) —— B 的 5 与 40 跨度最大，写反立刻显形。
                Assert.Equal("A,A,A,A,B,B,B,B,C", string.Join(",", rows.Select(r => r.Grp)));
                Assert.Equal(new[] { 10m, 10m, 10m, 10m, 5m, 5m, 5m, 5m, 100m },
                    rows.Select(r => r.Lo).ToArray());
                Assert.Equal(new[] { 30m, 30m, 30m, 30m, 40m, 40m, 40m, 40m, 100m },
                    rows.Select(r => r.Hi).ToArray());
            });
        }

        // ───────────────────── 排名函数 ─────────────────────

        /// <summary>
        /// <b>ROW_NUMBER() OVER (PARTITION BY … ORDER BY 主键)</b>：组内从 1 连续编号。
        /// <para>
        /// 排序键用<b>主键</b>而不是度量值：A 组有两行 20、B 组有三行 5，
        /// 按度量值排时并列行的编号是<b>非确定</b>的（各库实现不同），断言只能容忍集合相等 ——
        /// 那样就测不出「编号错位」。用主键排序后每一行的编号唯一确定。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排名_ROW_NUMBER_分区编号(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        x.Grp,
                        Rn = Sql.Window.RowNumber(x.Grp, x.Id)
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                // A 组 id 1..4 → 1,2,3,4；B 组 id 5..8 → 1,2,3,4；C 组 9 → 1。
                Assert.Equal("1:1,2:2,3:3,4:4,5:1,6:2,7:3,8:4,9:1",
                    string.Join(",", rows.Select(r => r.Id + ":" + r.Rn)));
            });
        }

        /// <summary>
        /// <b>RANK() 与 DENSE_RANK() 的并列差异</b>：这是两种排名唯一的区别所在。
        /// <para>
        /// 组 A（10/20/20/30）：<c>RANK</c> = 1,2,2,<b>4</b>（跳跃），<c>DENSE_RANK</c> = 1,2,2,<b>3</b>（不跳）。
        /// 组 B（5/5/5/40）：<c>RANK</c> = 1,1,1,<b>4</b>，<c>DENSE_RANK</c> = 1,1,1,<b>2</b>。
        /// 若种子没有并列，两列会完全相同，这条就白测了 —— 所以并列是刻意设计的。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排名_RANK_与_DENSE_RANK_并列差异(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new
                    {
                        x.Id,
                        x.Grp,
                        R = Sql.Window.Rank(x.Grp, x.Amount),
                        Dr = Sql.Window.DenseRank(x.Grp, x.Amount)
                    })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal("1,2,2,4,1,1,1,4,1",
                    string.Join(",", rows.Select(r => r.R)));
                Assert.Equal("1,2,2,3,1,1,1,2,1",
                    string.Join(",", rows.Select(r => r.Dr)));

                // 两列必须真的不同（防「两个函数渲染成同一个」）。
                Assert.NotEqual(string.Join(",", rows.Select(r => r.R)),
                    string.Join(",", rows.Select(r => r.Dr)));
            });
        }

        /// <summary>
        /// <b>NTILE(n) OVER (PARTITION BY … ORDER BY 主键)</b>：把每组尽量均分到 n 个桶。
        /// <para>
        /// 组 A/B 各 4 行 + NTILE(2) ⇒ 每桶 2 行（编号 1,1,2,2）；组 C 只有 1 行 ⇒ 全部落 1 号桶。
        /// 这条同时证明五家都支持 NTILE（SQL Server 2005+ / PG 8.4+ / Oracle 9i+ /
        /// MySQL <b>8.0</b>+ / SQLite <b>3.28</b>+，本项目基线 MySQL 8.0、SQLite 3.39）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排名_NTILE_分桶(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRow>("w")
                    .Select(x => new { x.Id, x.Grp, Bucket = Sql.Window.Ntile(2, x.Grp, x.Id) })
                    .OrderBy(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal("1,1,2,2,1,1,2,2,1",
                    string.Join(",", rows.Select(r => r.Bucket)));
            });
        }

        /// <summary>
        /// <b>每组前 N 条</b>：窗口函数在 WHERE 阶段尚不可见，必须先投影再包一层派生表过滤。
        /// <para>
        /// 这是窗口最常见的实战用法，也是<b>唯一能同时验到</b>「窗口 + 子查询作数据源 + 外层过滤」的组合；
        /// Oracle 在这里还会暴露「派生表别名不能带 AS」的差异（带 AS 报 ORA-00933）。
        /// </para>
        /// <para>
        /// 期望：A 取 id 1,2；B 取 id 5,6；C 取 id 9 ⇒ 共 5 行（RN≤2）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 窗口_每组前N条_派生表过滤(DbEngine engine)
        {
            WindowScratch.Run(engine, delegate(WaahDBLContext db)
            {
                var rows = db.From<SmokeWinRanked>("t")
                    .WithSubQuery("t", () => db.From<SmokeWinRow>("w")
                        .Select(x => new SmokeWinRanked
                        {
                            Id = x.Id,
                            Grp = x.Grp,
                            Amount = x.Amount,
                            Rn = Sql.Window.RowNumber(x.Grp, x.Id)
                        }))
                    .Where(t => t.Rn <= 2)
                    .Select(t => new { t.Id, t.Grp, t.Rn })
                    .OrderBy(t => new object[] { t.Id })
                    .ToList();

                Assert.Equal("1:A:1,2:A:2,5:B:1,6:B:2,9:C:1",
                    string.Join(",", rows.Select(r => r.Id + ":" + r.Grp + ":" + r.Rn)));
            });
        }

    }
}
