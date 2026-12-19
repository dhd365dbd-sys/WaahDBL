using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 批量插入的跨方言渲染（V71 收敛后）：Oracle INSERT INTO SELECT UNION ALL vs 其余多行 VALUES。
    /// <para>
    /// V71 起批量插入统一走 <c>InsertInto&lt;T&gt;().Values(IEnumerable&lt;T&gt;)</c>，
    /// 原独立 <c>BulkInsert</c> 入口已删除。本文件覆盖「实体直传批量」在各方言的渲染金样。
    /// </para>
    /// </summary>
    public class BulkRenderingTests
    {
        [Fact]
        public void Oracle_批量Insert_渲染INSERT_INTO_SELECT_UNION_ALL()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.InsertInto<PpLotDetail>()
                    .Columns(p => new { p.LotNo, p.Seq })
                    .Values(new[] {
                        new PpLotDetail { LotNo = "A", Seq = 1 },
                        new PpLotDetail { LotNo = "B", Seq = 2 }
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_PP_Lotdetail\" (\"lot_no\", \"Seq\")"
                    + " SELECT :p0, :p1 FROM dual"
                    + " UNION ALL SELECT :p2, :p3 FROM dual",
                    sql);
            }
        }

        [Fact]
        public void Oracle_批量Insert_单行_仍走VALUES()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.InsertInto<PpLotDetail>()
                    .Columns(p => new { p.LotNo, p.Seq })
                    .Values(new[] { new PpLotDetail { LotNo = "A", Seq = 1 } })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_PP_Lotdetail\" (\"lot_no\", \"Seq\") VALUES (:p0, :p1)",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_批量Insert_渲染多行VALUES()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.InsertInto<PpLotDetail>()
                    .Columns(p => new { p.LotNo, p.Seq })
                    .Values(new[] {
                        new PpLotDetail { LotNo = "A", Seq = 1 },
                        new PpLotDetail { LotNo = "B", Seq = 2 }
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Seq])"
                    + " VALUES (@p0, @p1), (@p2, @p3)",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_批量Insert_不写列_排除自增列()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // PpLotDetail 的 Id 是自增主键，不写列时自动排除。
                string sql = db.InsertInto<PpLotDetail>()
                    .Values(new[] {
                        new PpLotDetail { LotNo = "A", Seq = 1 },
                        new PpLotDetail { LotNo = "B", Seq = 2 }
                    })
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Barcode], [Seq], [qty], [created_at])"
                    + " VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)",
                    sql);
            }
        }
    }
}
