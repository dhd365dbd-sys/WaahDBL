using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL;
using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// UPSERT 冒烟测试专用实体。映射到临时表 <c>waahdbltest.smoke_upsert</c>。
    /// <para>
    /// 复合主键（<c>lot_no</c> + <c>seq</c>，均<b>非自增</b>）：既验证「冲突键推断 = 复合主键」，
    /// 也验证「插入列排除自增列」（主键列参与插入，而省略 WhenMatched 时被排除在更新清单外）。
    /// </para>
    /// </summary>
    [Table("smoke_upsert", Schema = RealDbTargets.TestSchema)]
    public class UpsertScratch
    {
        [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
        public string LotNo { get; set; }

        [Column(IsPrimary = true)]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 2)]
        public decimal Qty { get; set; }

        [Column(Name = "remark", Length = 200)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// <c>waahdbltest.smoke_upsert</c> 临时表的建/灌/删（UPSERT 冒烟测试专用）。
    /// <para>
    /// <b>边界</b>：只碰这一张表，绝不碰 AdventureWorks 的业务表。表名以 <c>smoke</c> 开头，
    /// 符合库指纹 <c>NOT LIKE 'smoke%'</c> 的排除约定。用完即删，不留垃圾。
    /// </para>
    /// </summary>
    internal static class RealDbUpsertScratch
    {
        /// <summary>表名（各库同名，落在各自的 dbo 里）。</summary>
        internal const string TableName = "smoke_upsert";

        /// <summary>冒烟测试灌入的行数（用户要求 &gt; 10 万）。</summary>
        internal const int RowCount = 100000;

        /// <summary>按方言引用该表。</summary>
        internal static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        /// <summary>建表（幂等：不存在才建）。</summary>
        internal static void EnsureExists(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(CreateTableDdl(engine));
        }

        /// <summary>删表（清理：用例结束无论如何都执行）。</summary>
        internal static void Drop(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(DropTableDdl(engine));
        }

        /// <summary>
        /// 灌 <see cref="RowCount"/> 行种子数据。
        /// <para>
        /// 灌数走<b>原生 SQL</b>（各库一条序列生成语句），因为这一步是「准备数据」而非「测试 ORM」——
        /// 用 ORM 逐批灌 10 万行既慢又把「批量插入」与「Upsert」两条被测路径搅在一起。
        /// 生成的键是 <c>LOT-000001</c> … <c>LOT-100000</c>，seq 恒为 1，qty 恒为 10.00。
        /// </para>
        /// </summary>
        internal static void Seed(DbEngine engine, WaahDBLContext db)
        {
            // MySQL 递归 CTE 有深度限制（默认 1000），灌 10 万行前须先提高会话变量。
            if (engine == DbEngine.MySql)
            {
                db.Ado.ExecuteSql("SET SESSION cte_max_recursion_depth = " + (RowCount + 1000));
            }

            db.Ado.ExecuteSql(SeedDdl(engine));
        }

        /// <summary>各库 DROP 各写一份（Oracle 无 <c>DROP TABLE IF EXISTS</c>，用 PL/SQL 幂等）。</summary>
        private static string DropTableDdl(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return "BEGIN "
                    + "EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_upsert\"';"
                    + "EXCEPTION WHEN OTHERS THEN "
                    + "IF SQLCODE != -942 THEN RAISE; END IF; "
                    + "END;";
            }

            return "DROP TABLE IF EXISTS " + Rel(engine);
        }

        /// <summary>各库 DDL 各写一份（复合主键 + 四个业务列）。</summary>
        private static string CreateTableDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "IF NOT EXISTS (SELECT * FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.name = '" + TableName + "' AND s.name = '" + RealDbTargets.TestSchema + "') "
                        + "CREATE TABLE [waahdbltest].[" + TableName + "] ("
                        + "[lot_no] nvarchar(50) NOT NULL,"
                        + "[Seq] int NOT NULL,"
                        + "[qty] decimal(18,2) NOT NULL,"
                        + "[remark] nvarchar(200) NULL,"
                        + "PRIMARY KEY ([lot_no], [Seq]))";

                case DbEngine.MySql:
                    return "CREATE TABLE IF NOT EXISTS `waahdbltest`.`" + TableName + "` ("
                        + "`lot_no` varchar(50) NOT NULL,"
                        + "`Seq` int NOT NULL,"
                        + "`qty` decimal(18,2) NOT NULL,"
                        + "`remark` varchar(200) NULL,"
                        + "PRIMARY KEY (`lot_no`, `Seq`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return "BEGIN "
                        + "EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_smoke_upsert\" ("
                        + "\"lot_no\" VARCHAR2(50) NOT NULL, "
                        + "\"Seq\" NUMBER(10) NOT NULL, "
                        + "\"qty\" NUMBER(18,2) NOT NULL, "
                        + "\"remark\" VARCHAR2(200) NULL, "
                        + "PRIMARY KEY (\"lot_no\", \"Seq\"))';"
                        + "EXCEPTION WHEN OTHERS THEN "
                        + "IF SQLCODE != -955 THEN RAISE; END IF; "
                        + "END;";

                case DbEngine.Sqlite:
                    return "CREATE TABLE IF NOT EXISTS \"waahdbltest_smoke_upsert\" ("
                        + "\"lot_no\" TEXT NOT NULL,"
                        + "\"Seq\" INTEGER NOT NULL,"
                        + "\"qty\" REAL NOT NULL,"
                        + "\"remark\" TEXT NULL,"
                        + "PRIMARY KEY (\"lot_no\", \"Seq\"))";

                default:
                    return "CREATE TABLE IF NOT EXISTS \"waahdbltest\".\"" + TableName + "\" ("
                        + "\"lot_no\" varchar(50) NOT NULL,"
                        + "\"Seq\" int NOT NULL,"
                        + "\"qty\" numeric(18,2) NOT NULL,"
                        + "\"remark\" varchar(200) NULL,"
                        + "PRIMARY KEY (\"lot_no\", \"Seq\"))";
            }
        }

        /// <summary>各库灌数 SQL：生成 <see cref="RowCount"/> 行 <c>LOT-NNNNNN</c>。</summary>
        private static string SeedDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    // sys.all_objects 交叉自乘轻松给出 &gt; 10 万行，用 ROW_NUMBER 生成连续序号。
                    // ★ 必须 TOP 100000：两个 sys.all_objects（约数千行）cross join 会产出数百万行，
                    //   序号一旦超过 999999 就被 RIGHT(...,6) 截断成 '000000' → 主键冲突（重复 LOT-000000）。
                    return "INSERT INTO [waahdbltest].[" + TableName + "] ([lot_no], [Seq], [qty], [remark]) "
                        + "SELECT TOP " + RowCount + " 'LOT-' + RIGHT('000000' + CAST(ROW_NUMBER() OVER (ORDER BY a.object_id, b.object_id) AS varchar(10)), 6), 1, 10.00, 'seed' "
                        + "FROM sys.all_objects a CROSS JOIN sys.all_objects b";

                case DbEngine.MySql:
                    // 递归 CTE 生成 1..100000（会话变量已在 Seed 里预先调高）。
                    return "INSERT INTO `waahdbltest`.`" + TableName + "` (`lot_no`, `Seq`, `qty`, `remark`) "
                        + "WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < " + RowCount + ") "
                        + "SELECT CONCAT('LOT-', LPAD(n, 6, '0')), 1, 10.00, 'seed' FROM seq";

                case DbEngine.Oracle:
                    return "INSERT INTO \"waahdbltest_smoke_upsert\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") "
                        + "SELECT 'LOT-' || LPAD(LEVEL, 6, '0'), 1, 10.00, 'seed' FROM dual CONNECT BY LEVEL <= " + RowCount;

                case DbEngine.Sqlite:
                    return "WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < " + RowCount + ") "
                        + "INSERT INTO \"waahdbltest_smoke_upsert\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") "
                        + "SELECT 'LOT-' || printf('%06d', n), 1, 10.00, 'seed' FROM seq";

                default:
                    return "INSERT INTO \"waahdbltest\".\"" + TableName + "\" (\"lot_no\", \"Seq\", \"qty\", \"remark\") "
                        + "SELECT 'LOT-' || LPAD(g::text, 6, '0'), 1, 10.00, 'seed' FROM generate_series(1, " + RowCount + ") g";
            }
        }
    }
}
