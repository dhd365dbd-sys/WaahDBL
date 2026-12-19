using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <c>ValuesRaw</c>（D197）与其它链上能力的<b>组合</b>（D201 补齐）。
    /// <para>
    /// 三条一直没被测过的交叉路径：
    /// ① <c>ValuesRaw(...).Output(...)</c> —— OUTPUT 要求「一条 INSERT」，与
    ///    <c>Values(IEnumerable&lt;T&gt;)</c> 共用 <c>EnsureOutputFitsSingleStatement</c>，
    ///    但那条守卫此前只被实体路径覆盖；
    /// ② <c>ValuesRaw</c> 多行 + <c>BatchSize(1)</c> —— 分块渲染/执行走 <c>RenderChunk</c>，
    ///    与单条路径完全是两段代码；
    /// ③ 两者叠加时的边界（多行 Output 超容量必须构建期否决）。
    /// </para>
    /// <para>
    /// 这些组合的共同风险不是「跑不通」，而是「<b>只发了第一条却报成功</b>」——
    /// <c>ToRendered()</c> 天然只交付首块，所以断言必须落在真实执行次数上，
    /// 而不是 SQL 文本长得对不对。
    /// </para>
    /// </summary>
    public class InsertValuesRawCombinationTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        // ───────────────────────── ① ValuesRaw + Output ─────────────────────────

        [Fact]
        public void ValuesRaw与Output_可叠加_渲染出OUTPUT子句()
        {
            using (WaahDBLContext db = CreateContext(new FakeConnection()))
            {
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "L001", Qty = 1m, CreatedAt = Sql.Func.Now(), Status = "Open" })
                    .Output(o => o.Id)
                    .ToRendered();

                // 单条 INSERT … OUTPUT INSERTED."id" … VALUES (…)
                Assert.Contains("OUTPUT", rendered.Sql);
                Assert.Contains("INSERT", rendered.Sql);
                Assert.Contains("VALUES", rendered.Sql);
                Assert.Contains("NOW()", rendered.Sql);

                // 表达式格不产生参数：4 列里 created_at 是表达式 ⇒ 3 个参数。
                Assert.Equal(3, rendered.Parameters.Count);
            }
        }

        [Fact]
        public void ValuesRaw多行与Output_超容量_构建期否决()
        {
            using (WaahDBLContext db = CreateContext(new FakeConnection()))
            {
                // TestDialect 未声明语句参数上限 ⇒ 容量 = BatchSize，这里显式压到 2。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = "A", Qty = 1m })
                        .ValuesRaw(() => new { LotNo = "B", Qty = 2m })
                        .ValuesRaw(() => new { LotNo = "C", Qty = 3m })
                        .BatchSize(2)
                        .Output(o => o.Id);
                });

                Assert.Contains("OUTPUT", ex.Message);
                Assert.Contains("3", ex.Message);
                Assert.Contains("2", ex.Message);
            }
        }

        [Fact]
        public void ValuesRaw多行与Output_容量内_仍是一条语句()
        {
            using (WaahDBLContext db = CreateContext(new FakeConnection()))
            {
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", Qty = 1m })
                    .ValuesRaw(() => new { LotNo = "B", Qty = 2m })
                    .Output(o => o.Id)
                    .ToRendered();

                Assert.Contains("OUTPUT", rendered.Sql);

                // 两行 VALUES：参数应为 4 个（两行 × 两列），且只有一个 VALUES 关键字。
                Assert.Equal(4, rendered.Parameters.Count);
                Assert.Equal(1, CountOccurrences(rendered.Sql, "VALUES"));
            }
        }

        // ─────────────────── ② ValuesRaw 多行 + BatchSize(1) ───────────────────

        [Fact]
        public void ValuesRaw多行_BatchSize为1_每行各发一条SQL()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", Qty = 1m })
                    .ValuesRaw(() => new { LotNo = "B", Qty = 2m })
                    .ValuesRaw(() => new { LotNo = "C", Qty = 3m })
                    .BatchSize(1)
                    .Execute();

                // 三行 ⇒ 三条 INSERT；影响的 1 是假连接固定返回，累计应为 3。
                Assert.Equal(3, affected);
                Assert.Equal(3, connection.SqlLog.Count);
            }
        }

        [Fact]
        public void ValuesRaw多行_BatchSize为1_每条SQL只带本行的值()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", Qty = 1m })
                    .ValuesRaw(() => new { LotNo = "B", Qty = 2m })
                    .BatchSize(1)
                    .Execute();

                Assert.Equal(2, connection.SqlLog.Count);

                // 每条语句只应有自己那一对参数（参数名在块内独立编号，从 @p0 起）。
                for (int i = 0; i < connection.SqlLog.Count; i++)
                {
                    Assert.Contains("@p0", connection.SqlLog[i]);
                    Assert.Contains("@p1", connection.SqlLog[i]);
                    Assert.DoesNotContain("@p2", connection.SqlLog[i]);
                    Assert.Equal(1, CountOccurrences(connection.SqlLog[i], "VALUES"));
                }
            }
        }

        [Fact]
        public void ValuesRaw多行_BatchSize为1_表达式格在每块都保留()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", CreatedAt = Sql.Func.Now() })
                    .ValuesRaw(() => new { LotNo = "B", CreatedAt = Sql.Func.Now() })
                    .BatchSize(1)
                    .Execute();

                Assert.Equal(2, connection.SqlLog.Count);
                Assert.Contains("NOW()", connection.SqlLog[0]);
                Assert.Contains("NOW()", connection.SqlLog[1]);
            }
        }

        [Fact]
        public void ValuesRaw多行_BatchSize为1_渲染只交付首块是既有语义()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                // ToRendered 只交付首块（与实体批量同语义）——这里把它钉住，
                // 避免以后有人以为「ToRendered 能拿到全部行」。
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", Qty = 1m })
                    .ValuesRaw(() => new { LotNo = "B", Qty = 2m })
                    .BatchSize(1)
                    .ToRendered();

                Assert.Equal(1, CountOccurrences(rendered.Sql, "VALUES"));
                Assert.Equal(2, rendered.Parameters.Count);   // 只有首行的两列
            }
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }
    }
}
