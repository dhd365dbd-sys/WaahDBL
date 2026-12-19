using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 值级语义（D208）：两个「SQL 文本正确、值却是错的」跨库缺口。
    /// <para>
    /// 这两条都<b>不可能</b>被金样测试发现 —— 金样只钉 SQL 文本，而这里文本完全一样、
    /// 结果却差一位 / 差一个小数点。所以必须真库 + 边界值：
    /// </para>
    /// <list type="number">
    /// <item><b>整数列的 AVG</b>：SQL Server 的 <c>AVG(int)</c> 返回 int，<c>AVG(1,2)</c> = 1；
    /// 其余四家返回小数。终态 <c>Average(...)</c> 早已用能力位补了 <c>* 1.0</c>，
    /// 但表达式树形态 <c>Sql.Avg(...)</c> / <c>Sql.AvgIf(...)</c> 一直漏了这一步。</item>
    /// <item><b>Length 的尾随空格</b>：SQL Server 的 <c>LEN</c> 不数尾部空格
    /// （<c>LEN('abc  ')</c> = 3），其余四家数（= 5）。<c>CHAR(n)</c> 列会被数据库补齐，
    /// 于是这个差值不是边角而是系统性偏移，而 <c>Length</c> 的典型用途正是校验字段宽度。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ValueEdgeCasesTests
    {
        // ───────────────── ① 整数列的 AVG 不得被截断 ─────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整数列的Avg保留小数(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, "a", 1m);
                    Insert(db, "b", 2m);

                    // 自增 Id 连号 ⇒ 两行均值必然是 X.5。截断的话会拿到整数。
                    decimal plain = db.From<Scratch>().Select(x => new { A = Sql.Avg(x.Id) }).First().A;
                    Assert.Equal(0.5m, plain - Math.Floor(plain));

                    // 条件聚合走的是另一条构造路径（CASE 包住参数），同样不能截断。
                    decimal filtered = db.From<Scratch>()
                        .Select(x => new { A = Sql.AvgIf(x.Id, x.Qty > 0m) })
                        .First().A;
                    Assert.Equal(0.5m, filtered - Math.Floor(filtered));

                    // 对照：decimal 列本来就对，不能被这条修复改坏。
                    decimal dec = db.From<Scratch>().Select(x => new { A = Sql.Avg(x.Qty) }).First().A;
                    Assert.Equal(1.5m, dec);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ───────────────── ② Length 必须数尾随空格 ─────────────────

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Length数尾随空格(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, "abc  ", 1m);

                    // 列成员写法与 Sql.Func 写法必须给同一个答案（它们共用一个 SqlFunction.Length）。
                    int viaMember = db.From<Scratch>().Select(x => new { L = x.Name.Length }).First().L;
                    Assert.Equal(5, viaMember);

                    int viaFunc = db.From<Scratch>().Select(x => new { L = Sql.Func.Length(x.Name) }).First().L;
                    Assert.Equal(5, viaFunc);

                    // 字面量：不经列，直接进参数。
                    int viaLiteral = db.From<Scratch>().Select(x => new { L = Sql.Func.Length("abc  ") }).First().L;
                    Assert.Equal(5, viaLiteral);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Length对NULL仍返回NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, null, 1m);

                    // 修复手段是「参数后面接一个哨兵字符再减 1」——哨兵不能把 NULL 变成 1。
                    int? len = db.From<Scratch>()
                        .Select(x => new { L = (int?)Sql.Func.Length(x.Name) })
                        .First().L;

                    Assert.Null(len);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static void Insert(WaahDBLContext db, string name, decimal qty)
        {
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = name, Qty = qty, Flag = true, Created = new DateTime(2026, 1, 1) })
                .Execute();
        }
    }
}
