using System;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Integration.Tests
{
    /// <summary>V55 真库冒烟实体：订单（目标表）。</summary>
    [Table("v55_order")]
    public class V55Order
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "status", Length = 50)]
        public string Status { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 4)]
        public decimal Qty { get; set; }
    }

    /// <summary>V55 真库冒烟实体：明细（关联表）。</summary>
    [Table("v55_detail")]
    public class V55Detail
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 4)]
        public decimal Qty { get; set; }
    }

    /// <summary>V55 真库冒烟实体：行项目（第三张表，用来撑起"第 2 跳"）。</summary>
    [Table("v55_line")]
    public class V55Line
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "code", Length = 50)]
        public string Code { get; set; }
    }

    /// <summary>
    /// 多表 DML 非 INNER 连接的<b>真库</b>验收（V55）。
    /// <para>
    /// 渲染金样只能证明"SQL 文本长这样"，证明不了"语义对"。
    /// 本类把同一份链在 SQLite 上真跑一遍，用<b>受影响行数与列值</b>锁住
    /// 「LEFT 保留左表行」与「INNER 漏掉缺行」这两种语义的分野 ——
    /// 也就是默认拦下的那个"静默降级"到底改了什么。
    /// </para>
    /// <para>
    /// 数据形状（刻意让第 2 跳缺行）：
    /// <c>order(1,2,3)</c> · <c>detail(10→order1, 11→order2)</c> · <c>line(100→detail10)</c>
    /// ⇒ detail11 在 line 里没有对应行，order3 连 detail 都没有。
    /// </para>
    /// </summary>
    public class SqliteMultiTableDmlSmokeTests : IClassFixture<SqliteFixture>
    {
        private readonly SqliteFixture _fixture;

        public SqliteMultiTableDmlSmokeTests(SqliteFixture fixture)
        {
            _fixture = fixture;
            EnsureSchema();
        }

        // ─────────── ① 默认策略：非 INNER 直接拦 ───────────

        [Fact]
        public void 默认_带LeftJoin的多表Update_构建期拦下()
        {
            Reset();

            using (WaahDBLContext db = CreateContext(false))
            {
                // 与下面 ② 是同一条链，唯一差别是开关 —— 默认关闭时拦在 .Update<T>()。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<V55Order, V55Detail>("o", "d")
                        .LeftJoin<V55Order, V55Detail>((o, d) => o.Id == d.OrderId)
                        .Update<V55Order>();
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
            }
        }

        // ─────────── ② 开关打开：第 2 跳 LEFT 真跑，左表缺行照样更新 ───────────

        [Fact]
        public void 开关打开_第2跳LEFT_左表缺行也更新为NULL()
        {
            Reset();

            int affected;
            using (WaahDBLContext db = CreateContext(true))
            {
                affected = db.From<V55Order, V55Detail, V55Line>("o", "d", "l")
                    .InnerJoin<V55Order, V55Detail>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<V55Detail, V55Line>((d, l) => d.Id == l.OrderId)
                    .Update<V55Order>()
                    .Set<string, V55Detail, V55Line>(o => o.Status, (o, d, l) => l.Code)
                    .Where<V55Order, V55Detail, V55Line>((o, d, l) => o.Id == d.OrderId)
                    .Execute();
            }

            // order1 的 detail 有 line('A') ⇒ 写入 'A'；
            // order2 的 detail 没有 line ⇒ LEFT 保留该行、l.code 为 NULL ⇒ 写入 NULL。
            Assert.Equal(2, affected);
            Assert.Equal("A", ScalarText(1));
            Assert.True(IsStatusNull(2), "LEFT 语义下 order2 必须被更新（写成 NULL）；这里若仍是 NEW，说明 LEFT 被降级成了 INNER。");
            Assert.Equal("NEW", ScalarText(3));
        }

        // ─────────── ③ 对照：同一条链改 INNER ⇒ 缺行被漏掉（= 降级后的行为）───

        [Fact]
        public void 对照_同链改INNER_缺行的目标行不参与更新()
        {
            Reset();

            int affected;
            using (WaahDBLContext db = CreateContext(true))
            {
                affected = db.From<V55Order, V55Detail, V55Line>("o", "d", "l")
                    .InnerJoin<V55Order, V55Detail>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<V55Detail, V55Line>((d, l) => d.Id == l.OrderId)
                    .Update<V55Order>()
                    .Set<string, V55Detail, V55Line>(o => o.Status, (o, d, l) => l.Code)
                    .Where<V55Order, V55Detail, V55Line>((o, d, l) => o.Id == d.OrderId)
                    .Execute();
            }

            // 只有 order1 命中了 line；order2 被漏掉 —— 这正是"LEFT 被平移进 WHERE"后会发生的事。
            Assert.Equal(1, affected);
            Assert.Equal("A", ScalarText(1));
            Assert.Equal("NEW", ScalarText(2));
        }

        // ─────────── ④ 第 1 跳就是 LEFT：方言写不出，改用自连接写法 ───────────

        [Fact]
        public void 自连接写法_目标表侧LEFT_目标表全保留()
        {
            Reset();

            int affected;
            using (WaahDBLContext db = CreateContext(true))
            {
                // 目标表 o 另起一个别名 o2 进 FROM：o 与 o2 用 INNER 关联（第 1 跳，可平移），
                // "保留目标表所有行"的语义由 o2 ↔ d 的 LEFT 承担（第 2 跳，渲染成真正的 LEFT JOIN）。
                // ★ P66：From 里有两张同类型的 V55Order ⇒ 按类型不唯一，无参 `.Update<T>()` 已改为构建期抛；
                //   目标取链根别名 "o"（也正是这条链原先"静默取第 0 张"的结果）⇒ 行为与改造前一致。
                affected = db.From<V55Order, V55Order, V55Detail>("o", "o2", "d")
                    .InnerJoin<V55Order, V55Order>((o, o2) => o.Id == o2.Id)
                    .LeftJoin<V55Order, V55Detail>((o2, d) => o2.Id == d.OrderId)
                    .Update<V55Order>("o")
                    .Set<decimal, V55Order, V55Detail>(o => o.Qty, (o, o2, d) => d.Qty)
                    .Where<V55Order, V55Order, V55Detail>((o, o2, d) => o.Id == o2.Id)
                    .Execute();
            }

            Assert.Equal(3, affected);
            Assert.True(IsQty(1, 5.0), "order1 的 detail.qty = 5 应被写入");
            Assert.True(IsQty(2, 7.0), "order2 的 detail.qty = 7 应被写入");
            Assert.True(IsQtyNull(3), "order3 没有 detail ⇒ LEFT 保留该行并写入 NULL");
        }

        // ─────────── 夹子 ───────────

        private WaahDBLContext CreateContext(bool allowNonInner)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = _fixture.ConnectionString;
            options.ConnectionFactory = delegate(string cs) { return new SqliteConnection(cs); };
            options.AllowNonInnerJoinInMultiTableDml = allowNonInner;
            return new WaahDBLContext(options);
        }

        private void EnsureSchema()
        {
            Exec("DROP TABLE IF EXISTS v55_order;"
                + "DROP TABLE IF EXISTS v55_detail;"
                + "DROP TABLE IF EXISTS v55_line;"
                + "CREATE TABLE v55_order (Id INTEGER PRIMARY KEY, status TEXT, qty NUMERIC);"
                + "CREATE TABLE v55_detail (Id INTEGER PRIMARY KEY, order_id INTEGER, qty NUMERIC);"
                + "CREATE TABLE v55_line (Id INTEGER PRIMARY KEY, order_id INTEGER, code TEXT);");
        }

        private void Reset()
        {
            Exec("DELETE FROM v55_order; DELETE FROM v55_detail; DELETE FROM v55_line;"
                + "INSERT INTO v55_order VALUES (1, 'NEW', 0), (2, 'NEW', 0), (3, 'NEW', 0);"
                + "INSERT INTO v55_detail VALUES (10, 1, 5), (11, 2, 7);"
                + "INSERT INTO v55_line VALUES (100, 10, 'A');");
        }

        private void Exec(string sql)
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    command.ExecuteNonQuery();
                }
            }
        }

        private object Scalar(string sql)
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    return command.ExecuteScalar();
                }
            }
        }

        private string ScalarText(int id)
        {
            object value = Scalar("SELECT status FROM v55_order WHERE Id = " + id + ";");
            return value == null || value == DBNull.Value ? null : value.ToString();
        }

        private bool IsStatusNull(int id)
        {
            return ScalarText(id) == null;
        }

        private bool IsQty(int id, double expected)
        {
            object value = Scalar("SELECT qty FROM v55_order WHERE Id = " + id + ";");
            if (value == null || value == DBNull.Value)
            {
                return false;
            }

            return Math.Abs(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture) - expected) < 0.0001;
        }

        private bool IsQtyNull(int id)
        {
            object value = Scalar("SELECT qty FROM v55_order WHERE Id = " + id + ";");
            return value == null || value == DBNull.Value;
        }
    }
}
