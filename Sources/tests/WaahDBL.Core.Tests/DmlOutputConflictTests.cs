using System;
using System.Collections.Generic;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>实体直传批量 × OUTPUT 的互斥守卫</b>（V89 B3 前哨）。
    /// <para>
    /// 这三个组合此前都不报错，而是<b>渲染出一条意思不同的 SQL</b>：
    /// <list type="bullet">
    /// <item><c>Delete.Values(rows).Output(…)</c> ⇒ <c>DELETE FROM t OUTPUT …</c>（无 WHERE，删全表）；</item>
    /// <item><c>Update.Values(rows).Output(…)</c> ⇒ 抛「未配合 .Values」的<b>错误</b>报文；</item>
    /// <item><c>Insert.Values(rows).Output(…)</c> ⇒ 无视 <c>BatchSize</c>，全部行塞进一条 SQL。</item>
    /// </list>
    /// 前两条会改到不该改的行，第三条会在参数上限处炸。故一律构建期否决。
    /// </para>
    /// <para>
    /// <b>反向断言同样重要</b>：守卫只应在「批量 + Output」同时出现时触发，
    /// 不能把「只有批量」或「只有 Output」的常规路径一起砍掉 —— 那种错误
    /// 在只看正向用例时完全看不出来。
    /// </para>
    /// </summary>
    public class DmlOutputConflictTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<OrderProbe> Rows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe { Id = i + 1, LotNo = "L" + i, Qty = i + 1m, Status = "New" });
            }

            return rows;
        }

        /// <summary>
        /// <b>数据毁灭级</b>：批量删除 + OUTPUT。修前渲染 <c>DELETE … OUTPUT …</c> 无 WHERE，
        /// 传两行进去会删掉整张表。
        /// </summary>
        [Fact]
        public void Delete_批量与Output同用_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<OrderProbe>()
                        .Values(Rows(2))
                        .Output(o => new { o.Id })
                        .ToRendered();
                });

                Assert.Equal("批量 DELETE 与 OUTPUT", ex.Feature);
                Assert.Contains("没有 WHERE", ex.Message);
                Assert.Contains("删除整张表", ex.Message);
                // 报错发生在构建期：一条 SQL 都不该发出去（尤其是那条无 WHERE 的 DELETE）。
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>批量更新 + OUTPUT：修前抛的是「未配合 .Values」的误导报文，现在报文准确。</summary>
        [Fact]
        public void Update_批量与Output同用_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Qty)
                        .Values(Rows(2))
                        .Output((o, n) => new { n.Id })
                        .ToRendered();
                });

                Assert.Equal("批量 UPDATE 与 OUTPUT", ex.Feature);
                Assert.Contains("改动整张表", ex.Message);
                // 不能再说「未配合 .Values 使用」—— 明明配了，那是把用户往错方向指。
                Assert.DoesNotContain("未配合", ex.Message);
            }
        }

        /// <summary>空集合 + OUTPUT：没有行可插，<c>OUTPUT inserted</c> 无从取值，渲染会缺 VALUES。</summary>
        [Fact]
        public void Insert_空集合与Output同用_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Values(new List<OrderProbe>())
                        .Output(o => new { o.Id })
                        .ToRendered();
                });

                Assert.Equal("INSERT 批量与 OUTPUT", ex.Feature);
                Assert.Contains("空集合", ex.Message);
            }
        }

        /// <summary>
        /// 行数超过单条语句容量 + OUTPUT：修前 <c>BatchSize(2)</c> 被静默忽略，5 行仍只发 1 条 SQL。
        /// </summary>
        [Fact]
        public void Insert_超过单条容量与Output同用_构建期否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Values(Rows(5))
                        .BatchSize(2)
                        .Output(o => new { o.Id })
                        .ToRendered();
                });

                Assert.Equal("INSERT 批量与 OUTPUT", ex.Feature);
                Assert.Contains("超过", ex.Message);
                Assert.Contains("5 行", ex.Message);
                Assert.Contains("2 行", ex.Message);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：容量内的批量插入 + OUTPUT 必须放行（单条多行 VALUES + OUTPUT 是合法的）。
        /// 防「只要看见 Values 就否决」这种把常用路径一起砍掉的改法。
        /// </summary>
        [Fact]
        public void Insert_容量内与Output同用_放行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Values(Rows(2))
                    .Output(o => new { o.Id })
                    .ToRendered().Sql;

                Assert.Contains("OUTPUT inserted.Id", sql);
                Assert.Contains("VALUES", sql);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：批量删除<b>不</b>配 Output 时仍按主键生成 WHERE ——
        /// 守卫只该拦「批量 + Output」，不该影响批量本身的语义。
        /// </summary>
        [Fact]
        public void Delete_批量不带Output_仍按主键定位()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Delete<OrderProbe>().Values(Rows(2)).ToRendered().Sql;

                Assert.Contains("WHERE", sql);
                Assert.Contains("\"Id\" IN", sql);
            }
        }

        /// <summary>
        /// <b>反向断言</b>：单语句（Where 形态）的 OUTPUT 不受影响，这是被推荐的那条出路。
        /// </summary>
        [Fact]
        public void Delete_单语句带Where与Output_放行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Delete<OrderProbe>()
                    .Where(o => o.Status == "New")
                    .Output(o => new { o.Id })
                    .ToRendered().Sql;

                Assert.Contains("OUTPUT deleted.Id", sql);
                Assert.Contains("WHERE", sql);
            }
        }

        /// <summary>
        /// <b>AOP 语句类别必须跟着算子走</b>：<c>OutputQuery</c> 同时服务 INSERT / UPDATE / DELETE
        /// 三种 OUTPUT，此前一律标成 <c>Insert</c> ⇒ 审计事件里 UPDATE 被记成插入。
        /// 不影响结果集，但审计日志是排查写入来源的第一手材料，标签错了比缺字段更误导。
        /// </summary>
        [Fact]
        public void Output的Aop语句类别_按DML算子区分()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                List<SqlStatementKind> kinds = new List<SqlStatementKind>();
                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { kinds.Add(e.Kind); };

                db.InsertInto<OrderProbe>()
                    .Values(Rows(1))
                    .Output(o => new { o.Id })
                    .ToList();

                db.Update<OrderProbe>()
                    .Set(o => o.Qty, 2m)
                    .Where(o => o.Id == 1)
                    .Output((o, n) => new { n.Id })
                    .ToList();

                db.Delete<OrderProbe>()
                    .Where(o => o.Id == 1)
                    .Output(o => new { o.Id })
                    .ToList();

                Assert.Equal(3, kinds.Count);
                Assert.Equal(SqlStatementKind.Insert, kinds[0]);
                Assert.Equal(SqlStatementKind.Update, kinds[1]);
                Assert.Equal(SqlStatementKind.Delete, kinds[2]);
            }
        }
    }
}
