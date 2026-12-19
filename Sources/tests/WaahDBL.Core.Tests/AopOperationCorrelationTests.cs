using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量执行在 AOP 上应当「一次操作、多条语句」可关联</b>（V90 追加）。
    /// <para>
    /// <b>问题</b>：批量 DML 会把 N 行拆成多条 SQL（250 行 → 3 条），命令级事件因此触发 3 次。
    /// 想让日志/审计侧「把这次批量记为一条」的人只有两个选择：自己按时间窗口猜，
    /// 或者把 3 条当成 3 次独立写入 —— 后者会让审计台账严重失真
    /// （同一个业务动作被记成 3 笔）。
    /// </para>
    /// <para>
    /// <b>做法</b>：命令级事件带上 <c>OperationId</c>（同一次逻辑操作共享）+ 
    /// <c>StatementIndex</c>（该操作内的第几条）。审计侧按 <c>OperationId</c> 分组
    /// 就是「一次审计」，展开才看每块的参数。
    /// </para>
    /// <para>
    /// ★ <b>「审计的是 SQL，不是执行次数」</b>：多块 SQL 是<b>同一条模板的多次执行</b>，
    /// 差别只在参数。所以聚合的键是「操作」，不是「语句文本」——
    /// 若按文本去重，不同参数的两块会被误并成一块。
    /// </para>
    /// </summary>
    public class AopOperationCorrelationTests
    {
        /// <summary>
        /// <b>一次批量分 3 块 ⇒ 3 条事件共享同一个 <c>OperationId</c>，序号 0/1/2</b>。
        /// <para>
        /// 这条只订阅 <c>Executed</c>（不订阅 <c>OperationExecuted</c>）——
        /// 同时验证「只订阅命令级也能拿到操作 id」，这是放宽作用域创建条件的意义所在。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量分块_同一次操作共享OperationId()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<string> ids = new List<string>();
                List<int> indexes = new List<int>();

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    ids.Add(e.OperationId);
                    indexes.Add(e.StatementIndex);
                };

                List<OrderProbe> rows = new List<OrderProbe>();
                for (int i = 0; i < 250; i++)
                {
                    rows.Add(new OrderProbe
                    {
                        LotNo = "L" + i,
                        Qty = i,
                        CreatedAt = new DateTime(2026, 1, 1),
                        Status = "n"
                    });
                }

                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.Qty, x.CreatedAt, x.Status })
                    .Values(rows)
                    .BatchSize(100)
                    .Execute();

                // 250 行 / 100 = 3 块。
                Assert.Equal(3, ids.Count);

                Assert.False(string.IsNullOrEmpty(ids[0]), "批量执行必须有 OperationId，否则无法聚合成一次审计。");
                Assert.Equal(ids[0], ids[1]);
                Assert.Equal(ids[0], ids[2]);

                Assert.Equal(new[] { 0, 1, 2 }, indexes.ToArray());
            }
        }

        /// <summary>
        /// <b>两次独立执行 ⇒ 两个不同的 <c>OperationId</c></b>。
        /// <para>
        /// 防的是「把 id 做成静态/单例」这类退化 —— 那样所有操作的审计会被并成一条。
        /// </para>
        /// </summary>
        [Fact]
        public void 两次独立操作_OperationId不同()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<string> ids = new List<string>();

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    ids.Add(e.OperationId);
                };

                List<OrderProbe> rows = new List<OrderProbe>
                {
                    new OrderProbe { LotNo = "a", CreatedAt = new DateTime(2026, 1, 1) }
                };

                for (int round = 0; round < 2; round++)
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(x => new { x.LotNo, x.CreatedAt })
                        .Values(rows)
                        .Execute();
                }

                Assert.Equal(2, ids.Count);
                Assert.NotEqual(ids[0], ids[1]);
            }
        }

        /// <summary>
        /// <b>操作级汇总的 id 与命令级逐字相同</b> —— 否则「汇总」与「明细」对不起来。
        /// </summary>
        [Fact]
        public void 操作级与命令级_OperationId一致()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string commandLevelId = null;
                string operationLevelId = null;

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    if (commandLevelId == null)
                    {
                        commandLevelId = e.OperationId;
                    }
                };

                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e)
                {
                    operationLevelId = e.OperationId;
                };

                List<OrderProbe> rows = new List<OrderProbe>();
                for (int i = 0; i < 250; i++)
                {
                    rows.Add(new OrderProbe { LotNo = "L" + i, CreatedAt = new DateTime(2026, 1, 1) });
                }

                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.CreatedAt })
                    .Values(rows)
                    .BatchSize(100)
                    .Execute();

                Assert.False(string.IsNullOrEmpty(commandLevelId));
                Assert.Equal(commandLevelId, operationLevelId);
            }
        }

        /// <summary>
        /// <b>不在操作作用域内的执行 ⇒ <c>OperationId</c> 为 null、序号为 -1</b>。
        /// <para>
        /// <c>db.Ado.*</c> 是「直接丢一条 SQL 给数据库」，没有"一次操作"的概念 ——
        /// 伪造一个 id 会让审计侧以为它属于某次批量。
        /// </para>
        /// </summary>
        [Fact]
        public void 直接执行的裸SQL_没有操作归属()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string operationId = "not-set";
                int statementIndex = 99;

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    operationId = e.OperationId;
                    statementIndex = e.StatementIndex;
                };

                db.Ado.ExecuteSql("UPDATE t_order SET status = 'x' WHERE Id = 1");

                Assert.Null(operationId);
                Assert.Equal(-1, statementIndex);
            }
        }

        /// <summary>
        /// <b>值审计也带 <c>OperationId</c>，但只在实际执行时为非 null</b>。
        /// <para>
        /// 批量写入时值审计按「行 × 列」触发成百上千次；审计侧想记的是<b>一次写入操作</b>，
        /// 不是上千条记录 —— 拿 id 分组 + <c>RowIndex</c> 定位才能还原。
        /// </para>
        /// <para>
        /// <c>ToRendered()</c> 只是预览（没写库），不该被算成一次操作 ⇒ id 为 null。
        /// 这条同时锁住「预览不会污染审计台账」。
        /// </para>
        /// </summary>
        [Fact]
        public void 值审计_执行时带OperationId_预览时为null()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<string> ids = new List<string>();

                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    ids.Add(e.OperationId);
                };

                List<OrderProbe> rows = new List<OrderProbe>
                {
                    new OrderProbe { LotNo = "a", CreatedAt = new DateTime(2026, 1, 1) },
                    new OrderProbe { LotNo = "b", CreatedAt = new DateTime(2026, 1, 1) }
                };

                // ① 预览：不在操作作用域内。
                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.CreatedAt })
                    .Values(rows)
                    .ToRendered();

                Assert.NotEmpty(ids);

                for (int i = 0; i < ids.Count; i++)
                {
                    Assert.Null(ids[i]);
                }

                // ② 真实执行：同一个 id。
                ids.Clear();

                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.CreatedAt })
                    .Values(rows)
                    .Execute();

                Assert.NotEmpty(ids);

                for (int i = 0; i < ids.Count; i++)
                {
                    Assert.False(string.IsNullOrEmpty(ids[i]), "执行期的值审计必须带 OperationId。");
                    Assert.Equal(ids[0], ids[i]);
                }
            }
        }

        /// <summary>
        /// <b>纯整块时：所有语句的 SQL 文本逐字相同 ⇒ 只需存一份模板</b>。
        /// <para>
        /// 实测（200 行 / 100 = 2 块）：两块文本都是 2965 字符、<b>完全一致</b>，
        /// 只有参数值不同（各 400 个）。这正是「用户代码只调一次方法，内部重复执行」的形态 ——
        /// 审计侧不该把同一段 2965 字符存两遍。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量模板_整块逐字相同_只存一份()
        {
            using (WaahDBLContext db = CreateContext())
            {
                AopOperationEventArgs captured = null;

                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e)
                {
                    captured = e;
                };

                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.Qty, x.CreatedAt, x.Status })
                    .Values(BuildRows(200))
                    .BatchSize(100)
                    .Execute();

                Assert.NotNull(captured);
                Assert.Equal(2, captured.Statements.Count);

                Assert.Equal(1, captured.DistinctSqlCount);
                Assert.Equal(captured.Statements[0].Sql, captured.SqlTemplate);
                Assert.Equal(captured.Statements[0].Sql, captured.Statements[1].Sql);
            }
        }

        /// <summary>
        /// <b>有残块时：不同文本是 2 份</b>（末块更短，是同一模板按行数截断）。
        /// <para>
        /// 250 行 / 100 ⇒ 100 + 100 + 50。前两块逐字相同，末块是模板的截断版 ——
        /// 断言 <c>DistinctSqlCount == 2</c> 而不是「全部相同」，避免让人以为
        /// 只存一份模板就能覆盖所有情况。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量模板_含残块时不同文本为两份()
        {
            using (WaahDBLContext db = CreateContext())
            {
                AopOperationEventArgs captured = null;

                db.Aop.OperationExecuted += delegate(object s, AopOperationEventArgs e)
                {
                    captured = e;
                };

                db.InsertInto<OrderProbe>()
                    .Columns(x => new { x.LotNo, x.Qty, x.CreatedAt, x.Status })
                    .Values(BuildRows(250))
                    .BatchSize(100)
                    .Execute();

                Assert.NotNull(captured);
                Assert.Equal(3, captured.Statements.Count);

                Assert.Equal(2, captured.DistinctSqlCount);
                Assert.Equal(captured.Statements[0].Sql, captured.Statements[1].Sql);
                Assert.True(
                    captured.Statements[2].Sql.Length < captured.Statements[0].Sql.Length,
                    "末块只有 50 行，SQL 必须比整块短（同一模板的截断）。");
            }
        }

        private static List<OrderProbe> BuildRows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);

            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe
                {
                    LotNo = "L" + i,
                    Qty = i,
                    CreatedAt = new DateTime(2026, 1, 1),
                    Status = "n"
                });
            }

            return rows;
        }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            return new WaahDBLContext(options);
        }
    }
}
