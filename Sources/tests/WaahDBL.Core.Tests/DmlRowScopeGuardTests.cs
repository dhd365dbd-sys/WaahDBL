using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>无 WHERE 的 UPDATE / DELETE 拦截</b>（V90）。
    /// <para>
    /// <b>此前是什么样</b>：<c>db.Update&lt;T&gt;().Set(…).Execute()</c> 少写一个 <c>.Where(...)</c>，
    /// 产物就是一条没有 WHERE 的 UPDATE —— 数据库照单全收，改掉整张表，并返回一个
    /// 看起来完全正常的影响行数。全库没有一处 <c>EnsureHasWhere</c>，这条路径<b>完全没有守</b>。
    /// 它是整个库里唯一能一次毁掉整张表的入口。
    /// </para>
    /// <para>
    /// <b>为什么是「否决 + 显式逃生」而不是「直接禁死」</b>：全表 UPDATE / DELETE 是合法需求
    /// （清空、整表刷状态、临时表重算）。禁死会把人逼回 <c>Ado.ExecuteSql</c>，那里连参数化
    /// 都要自己负责，<b>更不安全</b>。所以留 <c>AllowAllRows()</c> 作意图声明。
    /// </para>
    /// <para>
    /// <b>反向断言同样重要</b>：守卫不能把「有 Where」和「实体直传批量（主键定位）」一起砍掉 ——
    /// 这类错误只看正向用例是看不出来的。
    /// </para>
    /// </summary>
    public class DmlRowScopeGuardTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        // ─────────────────── 一、四个入口都必须拦 ───────────────────

        /// <summary>单表 UPDATE：没有 Where ⇒ 构建期否决，且<b>一条 SQL 都不发</b>。</summary>
        [Fact]
        public void 单表Update_无Where_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Status, "x")
                        .Execute();
                });

                Assert.Equal("UPDATE 无 Where", ex.Feature);
                Assert.Contains("整张表", ex.Message);
                // 报文必须直接给出那个可执行的出路，否则用户只能猜怎么写。
                Assert.Contains("AllowAllRows", ex.Message);

                // 否决发生在构建期 ⇒ 连一条 SQL 都不该发出去（尤其是那条无 WHERE 的 UPDATE）。
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>单表 DELETE：判据同 UPDATE，但报文里的算子名必须是 DELETE。</summary>
        [Fact]
        public void 单表Delete_无Where_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<OrderProbe>().Execute();
                });

                Assert.Equal("DELETE 无 Where", ex.Feature);
                Assert.Contains("DELETE", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// 多表 UPDATE：FROM 已经带 JOIN ⇒ 没有 Where 时会把<b>整条连接结果</b>对应的目标行全改掉，
        /// 危险面比单表更大。
        /// </summary>
        [Fact]
        public void 多表Update_无Where_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Update<OrderProbe>()
                        .Set(o => o.Status, "x")
                        .ToRendered();
                });

                Assert.Equal("UPDATE 无 Where", ex.Feature);
                Assert.Contains("AllowAllRows", ex.Message);
            }
        }

        /// <summary>多表 DELETE 同理。</summary>
        [Fact]
        public void 多表Delete_无Where_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Delete<OrderProbe>()
                        .ToRendered();
                });

                Assert.Equal("DELETE 无 Where", ex.Feature);
            }
        }

        /// <summary>
        /// <b>渲染期也是构建期</b>：<c>ToRendered()</c> 不执行、只产文本，但它同样必须拦。
        /// 否则用户可以「渲染出来」再交给 <c>Ado.ExecuteSql</c> 跑，守卫就形同虚设。
        /// </summary>
        [Fact]
        public void ToRendered也要拦_不能只拦Execute()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>().Set(o => o.Status, "x").ToRendered();
                });
            }
        }

        // ─────────────────── 二、显式逃生：AllowAllRows ───────────────────

        /// <summary>
        /// <c>AllowAllRows()</c> 之后照常渲染，且产物<b>确实没有 WHERE</b> ——
        /// 这条正向断言同时守住「逃生口真的能通」和「它输出的就是全表语句」。
        /// </summary>
        [Fact]
        public void AllowAllRows_单表Update_放行且产物无WHERE()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.StartsWith("UPDATE ", sql);
                Assert.DoesNotContain("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>DELETE 同理。</summary>
        [Fact]
        public void AllowAllRows_单表Delete_放行且产物无WHERE()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Delete<OrderProbe>().AllowAllRows().ToRendered().Sql;

                Assert.StartsWith("DELETE ", sql);
                Assert.DoesNotContain("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>多表两个入口的逃生口也必须通（否则多表用户没有合法路径做全表操作）。</summary>
        [Fact]
        public void AllowAllRows_多表两个入口都放行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string updateSql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                string deleteSql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", updateSql);
                Assert.Contains("DELETE", deleteSql);
            }
        }

        // ─────────────────── 三、反向断言：不该拦的不能拦 ───────────────────

        /// <summary>有 Where 的常规路径照常渲染（守卫的判据是「有没有 Where」，不是「有没有调用 AllowAllRows」）。</summary>
        [Fact]
        public void 有Where_照常放行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string updateSql = db.Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where(o => o.Id == 1)
                    .ToRendered().Sql;

                string deleteSql = db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .ToRendered().Sql;

                Assert.Contains("WHERE", updateSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("WHERE", deleteSql, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// <b>实体直传批量 <c>.Values(rows)</c> 不受此守卫影响</b>：它的 WHERE 由主键构造，
        /// 范围天然有限。这条用例是防「顺手把批量路径也砍了」的回归。
        /// </summary>
        [Fact]
        public void 批量Values_不受守卫影响()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                var rows = new[]
                {
                    new OrderProbe { Id = 1, LotNo = "L1", Qty = 1m, Status = "New" },
                    new OrderProbe { Id = 2, LotNo = "L2", Qty = 2m, Status = "New" }
                };

                string updateSql = db.Update<OrderProbe>()
                    .Set(o => o.Qty)
                    .Values(rows)
                    .ToRendered().Sql;

                string deleteSql = db.Delete<OrderProbe>()
                    .Values(rows)
                    .ToRendered().Sql;

                // 批量路径的 WHERE 来自主键 ⇒ 一定存在。
                Assert.Contains("WHERE", updateSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("WHERE", deleteSql, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
