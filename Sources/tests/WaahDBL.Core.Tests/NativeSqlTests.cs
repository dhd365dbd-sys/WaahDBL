using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 原生 SQL 与存储过程测试（主计划 §5.6）。
    /// </summary>
    public class NativeSqlTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static DataTable BuildTable(params string[] columns)
        {
            DataTable table = new DataTable();
            for (int i = 0; i < columns.Length; i++)
            {
                table.Columns.Add(columns[i], typeof(string));
            }

            return table;
        }

        [Fact]
        public void SqlQuery_反射映射_列名大小写不敏感()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id", "LotNo");
            table.Rows.Add("1", "L001");

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlIdLotRow> rows = db.Ado.SqlQuery<NativeSqlIdLotRow>(
                    "SELECT Id, LotNo FROM t_order WHERE sn LIKE @p", new { p = "%A%" });

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
                Assert.Equal("L001", rows[0].LotNo);
            }
        }

        /// <summary>
        /// <b>少列也要抛</b>（D196）：结果集只覆盖部分可写属性时，缺列属性会静默保持 default ——
        /// 与「多列抛」对称，这里改成构建/执行期都别放过。
        /// </summary>
        [Fact]
        public void SqlQuery_少列_抛异常并列属性名()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("1");

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                TypeMappingException ex = Assert.Throws<TypeMappingException>(delegate
                {
                    db.Ado.SqlQuery<NativeSqlQtyRow>("SELECT Id FROM t");
                });

                Assert.Contains("Qty", ex.Message);
                Assert.Contains("静默", ex.Message);
            }
        }

        /// <summary>
        /// 逃生舱：确实只取部分列时，把不参与映射的属性标 <c>[Column(IsIgnore = true)]</c>，
        /// 少列守卫就只要求剩下的属性被覆盖。
        /// </summary>
        [Fact]
        public void SqlQuery_IsIgnore属性不参与少列守卫()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("1");

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlPartialRow> rows = db.Ado.SqlQuery<NativeSqlPartialRow>("SELECT Id FROM t");

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
                Assert.Null(rows[0].Note);
            }
        }

        [Fact]
        public void SqlQuery_未映射列_抛异常并列列名()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id", "unknown_col");
            table.Rows.Add("1", "x");

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                TypeMappingException ex = Assert.Throws<TypeMappingException>(delegate
                {
                    db.Ado.SqlQuery<OrderProbe>("SELECT Id, unknown_col FROM t", null);
                });

                Assert.Contains("unknown_col", ex.Message);
            }
        }

        [Fact]
        public void SqlQuery_手动映射()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("sn", "qty");
            table.Rows.Add("A100", "5");

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                var rows = db.Ado.SqlQuery(
                    "SELECT sn, qty FROM material WHERE created_at > @d",
                    new { d = DateTime.Now },
                    delegate(DbDataReader r)
                    {
                        return new { Sn = r.GetString(0), Qty = r.GetString(1) };
                    });

                Assert.Single(rows);
            }
        }

        [Fact]
        public void ExecuteSql_返回影响行数()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int n = db.Ado.ExecuteSql(
                    "UPDATE dbo.tb_PP_Lotdetail SET FINSIDELOTNO = @no WHERE FSN = @sn",
                    new { no = "", sn = "SN001" });

                Assert.Equal(3, n);
                Assert.Contains("UPDATE", connection.LastSql);
            }
        }

        [Fact]
        public void SqlScalar_可空decimal()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 42.5m;

            using (WaahDBLContext db = CreateContext(connection))
            {
                decimal? total = db.Ado.SqlScalar<decimal?>(
                    "SELECT SUM(qty) FROM material WHERE id = @id", new { id = 9 });

                Assert.Equal(42.5m, total);
            }
        }

        [Fact]
        public void SqlQuery_参数绑定_记录SQL含占位符()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable("Id");

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Ado.SqlQuery<OrderProbe>("SELECT * FROM t WHERE sn LIKE @p", new { p = "%A%" });

                Assert.Contains("@p", connection.LastSql);
            }
        }

        [Fact]
        public void SqlQuery_参与事务()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable("Id");

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (var tran = db.BeginTransaction())
                {
                    db.Ado.SqlQuery<OrderProbe>("SELECT * FROM t", null);
                    tran.Commit();
                }
            }

            // P22 + P24：BEGIN / COMMIT 都不下发（全归 ADO.NET）⇒ SqlLog 里只有业务语句。
            Assert.Single(connection.SqlLog);
            Assert.Contains("SELECT * FROM t", connection.SqlLog[0]);
        }

        // ══════════════ ⑫ 原生 SQL 反射映射的 NULL 守卫（P32） ══════════════

        /// <summary>
        /// <c>SqlQuery&lt;T&gt;</c> 走的是 <c>NativeSql.MapByReflection</c>（按列名匹配属性）。
        /// P32 之前该路径的 <c>IsDBNull</c> 分支直接 <c>SetValue(result, null)</c> ——
        /// 对非空值类型属性，反射会把 null 静默折成 <c>default(T)</c>。
        /// </summary>
        [Fact]
        public void SqlQuery_反射映射_读到NULL落到非空属性_抛()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Qty", typeof(decimal));
            table.Rows.Add(7, DBNull.Value);

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.Ado.SqlQuery<NativeSqlQtyRow>("SELECT Id, Qty FROM t");
                    });

                Assert.Contains("Qty", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void SqlQuery_反射映射_可空属性_放行并物化成null()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Qty", typeof(decimal));
            table.Rows.Add(7, DBNull.Value);

            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlNullableQtyRow> rows =
                    db.Ado.SqlQuery<NativeSqlNullableQtyRow>("SELECT Id, Qty FROM t");

                Assert.Single(rows);
                Assert.Equal(7, rows[0].Id);
                Assert.False(rows[0].Qty.HasValue);
            }
        }

        // ══════════════ ⑬ 存储过程 OUT 参数的 NULL 守卫（P32） ══════════════

        /// <summary>
        /// <c>ProcBuilder.ExecuteWithOutput&lt;T&gt;</c> 也是标量出口：驱动把 OUT 参数回填成
        /// <c>DBNull</c> 而 <c>T</c> 是非空值类型时，P32 之前直接 <c>return default(T)</c>
        /// ⇒ 存储过程明确回了 NULL，调用方却拿到 <c>0</c>。
        /// </summary>
        [Fact]
        public void Proc_Out参数读到NULL而目标非空值类型_抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.OutputParameterValue = DBNull.Value;   // 驱动回填 NULL

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, true);   // 第三参：支持存储过程 OUT 参数
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.Ado.Proc("usp_x").In("@SN", "sn").Out<int>("@Ret").ExecuteWithOutput<int>();
                    });

                Assert.Contains("int", ex.Message);
                // origin 是名词短语形态（methodShape = false）⇒ 消息里报 OUT 参数名，且不补 "()"。
                Assert.Contains("@Ret", ex.Message);
                Assert.DoesNotContain("@Ret()", ex.Message);
            }
        }

        [Fact]
        public void Proc_Out参数有值_正常返回()
        {
            FakeConnection connection = new FakeConnection();
            connection.OutputParameterValue = 42;   // 驱动回填 42

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, true);
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                int ret = db.Ado.Proc("usp_x").In("@SN", "sn").Out<int>("@Ret").ExecuteWithOutput<int>();
                Assert.Equal(42, ret);
            }
        }

        [Fact]
        public void Proc_Out参数读到NULL而目标可空类型_放行并返回null()
        {
            FakeConnection connection = new FakeConnection();
            connection.OutputParameterValue = DBNull.Value;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, true);
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                int? ret = db.Ado.Proc("usp_x").In("@SN", "sn").Out<int>("@Ret").ExecuteWithOutput<int?>();
                Assert.False(ret.HasValue);
            }
        }
    }

    /// <summary>反射映射探针：<c>Qty</c> 非空 <c>decimal</c>（NULL 落到它就是假数据）。</summary>
    public class NativeSqlQtyRow
    {
        public int Id { get; set; }

        public decimal Qty { get; set; }
    }

    /// <summary>反射映射探针：<c>Qty</c> 可空（NULL 能如实表达，守卫放行）。</summary>
    public class NativeSqlNullableQtyRow
    {
        public int Id { get; set; }

        public decimal? Qty { get; set; }
    }

    /// <summary>反射映射探针：只有两列，用来钉「列名大小写不敏感」而不用背着一堆缺列。</summary>
    public class NativeSqlIdLotRow
    {
        public int Id { get; set; }

        public string LotNo { get; set; }
    }

    /// <summary>反射映射探针：<c>Note</c> 标了 <c>IsIgnore</c>，不参与「少列」守卫。</summary>
    public class NativeSqlPartialRow
    {
        public int Id { get; set; }

        [WaahDBL.Metadata.Column(IsIgnore = true)]
        public string Note { get; set; }
    }
}
