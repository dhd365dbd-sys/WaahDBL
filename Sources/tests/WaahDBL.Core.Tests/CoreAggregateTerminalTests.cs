using System;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 聚合终态测试：用内存假连接驱动，断言 SumDistinct/AvgDistinct/All/ToScalar
    /// 内部构建的 SQL 正确（含 DISTINCT / 取反谓词），且返回值转换正确。
    /// </summary>
    public class CoreAggregateTerminalTests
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

        [Fact]
        public void SumDistinct_生成SUM_DISTINCT()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 150m))
            {
                decimal result = db.From<OrderProbe>().SumDistinct(o => o.Qty);

                Assert.Equal(150m, result);
                Assert.Equal(
                    "SELECT SUM(DISTINCT \"qty\") FROM \"dbo\".\"t_order\"",
                    connection.LastSql);
            }
        }

        [Fact]
        public void AvgDistinct_生成AVG_DISTINCT()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 7.5m))
            {
                decimal result = db.From<OrderProbe>().AvgDistinct(o => o.Qty);

                Assert.Equal(7.5m, result);
                Assert.Equal(
                    "SELECT AVG(DISTINCT \"qty\") FROM \"dbo\".\"t_order\"",
                    connection.LastSql);
            }
        }

        [Fact]
        public void Sum_不生成DISTINCT()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 200m))
            {
                decimal result = db.From<OrderProbe>().Sum(o => o.Qty);

                Assert.Equal(200m, result);
                Assert.Equal(
                    "SELECT SUM(\"qty\") FROM \"dbo\".\"t_order\"",
                    connection.LastSql);
            }
        }

        [Fact]
        public void All_NULL行算不满足_生成COUNT差()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 0L))
            {
                bool result = db.From<OrderProbe>().All(o => o.Qty > 0);

                Assert.True(result);

                // D218：All(p) ≡ COUNT(*) - COUNT(CASE WHEN p THEN 1 END) = 0。
                // CASE 省略 ELSE ⇒ p 为假或 UNKNOWN 时得 NULL，被外层的 COUNT 跳过，
                // 于是「不为真」的行（含 NULL 行）全被算进差里 —— 这是与 C# 对齐的关键。
                // 旧写法 `WHERE NOT p` 数不到 NULL 行（NOT UNKNOWN 仍是 UNKNOWN），故被替换。
                Assert.Equal(
                    "SELECT COUNT(*) - COUNT(CASE WHEN \"qty\" > @p0 THEN 1 END) FROM \"dbo\".\"t_order\"",
                    connection.LastSql);
            }
        }

        [Fact]
        public void All_没数到违反时返回true()
        {
            // 差值 > 0 即「有行不为真」⇒ false。这里让 FakeConnection 回 2（两行违反）。
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 2L))
            {
                Assert.False(db.From<OrderProbe>().All(o => o.Qty > 0));
            }
        }

        [Fact]
        public void All_空集返回true()
        {
            // 空集：COUNT(*)=0、COUNT(CASE…)=0，差 = 0 ⇒ true（C# 里空集合的 All 也是 true）。
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 0L))
            {
                Assert.True(db.From<OrderProbe>().All(o => o.Qty > 0));
            }
        }

        [Fact]
        public void ToScalar_投影单值_返回标量()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, 99L))
            {
                long result = db.From<OrderProbe>().ToScalar(o => o.Id);

                Assert.Equal(99L, result);

                // ★ ToScalar 只取一行 ⇒ SQL 上显式收敛（替身方言用 LIMIT 1）。
                //   此前这里不是这样的：投影是普通列时会返回多行，ExecuteScalar 只留第一行，
                //   而 SQL 没有任何限行 —— 「取哪一行」交给驱动，且多发 N-1 行数据。
                Assert.Equal(
                    "SELECT \"Id\" FROM \"dbo\".\"t_order\" LIMIT 1",
                    connection.LastSql);
            }
        }

        [Fact]
        public void ToScalar_读到NULL且目标非空值类型_抛()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, DBNull.Value))
            {
                // ⚠️ 本用例在 P27 之前断言的是 `Assert.Equal(0, result)` —— 那是把旧行为（静默
                //    返回 default）写成了断言。用户 2026-09-22 定调：「返回 DBNull.Value 就该抛」，
                //    因为 NULL 静默变 0 与 DTO 成员的情况是同一个缺陷，只是发生在单值形态上。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.From<OrderProbe>().ToScalar(o => o.Id); });

                Assert.Contains("ToScalar", ex.Message);
                Assert.Contains("int", ex.Message);
                Assert.Contains("NULL", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void ToScalar_读到NULL但目标可空_放行并返回null()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection, DBNull.Value))
            {
                // 目标改成 int? ⇒ 能如实表达 NULL ⇒ 放行（与守卫的判据一致）。
                int? result = db.From<OrderProbe>().ToScalar(o => (int?)o.Id);

                Assert.False(result.HasValue);
            }
        }
    }
}
