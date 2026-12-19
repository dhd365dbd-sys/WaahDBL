using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>ToScalar</c> 只取一行，而且是 SQL 上显式限行</b>（V90 / #141）。
    /// <para>
    /// <b>此前是什么样</b>：<c>ToScalar(o =&gt; o.Id)</c> 的投影是<b>普通列</b>（不是聚合），
    /// 数据库会返回多行；执行走 <c>ExecuteScalar()</c>，语义是「取第一行第一列」，
    /// 于是 N-1 行被<b>静默丢弃</b>，而 SQL 里<b>没有任何</b>限行子句 ——
    /// 「取哪一行」既没有写进 SQL，也没有写进文档，还白白传输了用不上的行。
    /// </para>
    /// <para>
    /// <b>现在</b>：行集在构建期就收敛成一行（<c>Take = 1</c>），
    /// SQL Server 出 <c>SELECT TOP (1)</c>、其余四家 <c>LIMIT 1</c> / <c>FETCH FIRST 1 ROWS ONLY</c>。
    /// 语义写清楚了：<b>返回这一行的值</b>，不是「断言结果只有一行」——
    /// 要唯一性请用 <c>Single()</c> / <c>SingleOrDefault()</c>（它们会读 2 行再判断）。
    /// </para>
    /// <para>
    /// ★ <b>为什么这条不能靠「多行就抛」来解决</b>：<c>ToScalar</c> 是「取一个值」的出口，
    /// 表里有多行是<b>常态</b>（<c>db.From&lt;City&gt;().ToScalar(c =&gt; c.Name)</c> 本来就有多行）；
    /// 抛异常会让这个出口在绝大多数真实表上直接不可用。限行才是它的本义。
    /// </para>
    /// </summary>
    public class ToScalarSingleRowTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection, object scalarResult)
        {
            connection.ScalarResult = scalarResult;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        /// <summary>核心断言：<c>ToScalar</c> 的 SQL 必须显式只取一行。</summary>
        [Fact]
        public void ToScalar_默认只取一行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 7L))
            {
                long value = db.From<OrderProbe>().ToScalar(o => o.Id);

                Assert.Equal(7L, value);
                Assert.Equal(
                    "SELECT \"Id\" FROM \"dbo\".\"t_order\" LIMIT 1",
                    connection.LastSql);
            }
        }

        /// <summary>带 WHERE 时限行仍然在（条件与限行是两件事，不能互相覆盖）。</summary>
        [Fact]
        public void ToScalar_带Where时仍限一行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 7L))
            {
                db.From<OrderProbe>().Where(o => o.Status == "New").ToScalar(o => o.Id);

                Assert.Equal(
                    "SELECT \"Id\" FROM \"dbo\".\"t_order\" WHERE \"status\" = @p0 LIMIT 1",
                    connection.LastSql);
            }
        }

        // ─────────────── 反向断言：收敛只属于 ToScalar，别把聚合也带上 ───────────────

        /// <summary>
        /// <c>SUM/MIN/MAX/AVG</c> 走同一个 <c>BuildScalar</c>，但<b>不是</b>单行收敛路径：
        /// 它们的投影本身就是聚合，结果恒为一行，加 <c>LIMIT</c> 是多余（某些方言在聚合
        /// 上还未必接受）。这条用例防「顺手把 singleRow 传成 true」。
        /// </summary>
        [Fact]
        public void 聚合族_不追加限行子句()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 200m))
            {
                db.From<OrderProbe>().Sum(o => o.Qty);
                Assert.Equal(
                    "SELECT SUM(\"qty\") FROM \"dbo\".\"t_order\"",
                    connection.LastSql);

                db.From<OrderProbe>().Max(o => o.Qty);
                Assert.Equal(
                    "SELECT MAX(\"qty\") FROM \"dbo\".\"t_order\"",
                    connection.LastSql);
            }
        }

        /// <summary><c>Count()</c> / <c>All()</c> 同样不受影响（它们用 BuildCount / extraWhere 路径）。</summary>
        [Fact]
        public void 计数与All_不追加限行子句()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 3L))
            {
                db.From<OrderProbe>().Count();
                Assert.DoesNotContain("LIMIT", connection.LastSql, StringComparison.OrdinalIgnoreCase);

                // All 的取值不影响 SQL 形状，重点看没有 LIMIT（否则 COUNT 会被截断成 1 行）。
                db.From<OrderProbe>().All(o => o.Qty > 0);
                Assert.DoesNotContain("LIMIT", connection.LastSql, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
