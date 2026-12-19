using System;
using WaahDBL;
using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 复合主键批量 Update/Delete 冒烟测试专用实体。映射到临时表 <c>waahdbltest.smoke_composite</c>。
    /// <para>
    /// <b>复合主键</b>（<c>lot_no + seq</c>，工厂表典型形态）：验证实体直传批量
    /// （<c>db.Update/Delete().Values(rows)</c>）在<b>复合主键</b>下走 OR 拼接定位、
    /// 而非单主键的 IN —— 行值构造器 <c>(a,b) IN ((..),(..))</c> 在 SQL Server / Oracle 不支持，
    /// 复合主键必须退化为 <c>(a=@a AND b=@b) OR ...</c>。
    /// </para>
    /// </summary>
    [Table("smoke_composite", Schema = RealDbTargets.TestSchema)]
    public class CompositeScratch
    {
        [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "seq", IsPrimary = true)]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 2)]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// <c>waahdbltest.smoke_composite</c> 临时表的建/删（复合主键批量 Update/Delete 冒烟测试专用）。
    /// <para>
    /// 只碰这一张表，绝不碰 AdventureWorks 业务表；表名以 <c>smoke</c> 开头，
    /// 符合库指纹 <c>NOT LIKE 'smoke%'</c> 的排除约定。用完即删。
    /// </para>
    /// </summary>
    internal static class RealDbCompositeScratch
    {
        internal const string TableName = "smoke_composite";

        internal static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        internal static void EnsureExists(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(CreateTableDdl(engine));
        }

        internal static void Drop(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(DropTableDdl(engine));
        }

        private static string DropTableDdl(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return "BEGIN "
                    + "EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_composite\"';"
                    + "EXCEPTION WHEN OTHERS THEN "
                    + "IF SQLCODE != -942 THEN RAISE; END IF; "
                    + "END;";
            }

            return "DROP TABLE IF EXISTS " + Rel(engine);
        }

        private static string CreateTableDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "IF NOT EXISTS (SELECT * FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.name = '" + TableName + "' AND s.name = '" + RealDbTargets.TestSchema + "') "
                        + "CREATE TABLE [waahdbltest].[" + TableName + "] ("
                        + "[lot_no] nvarchar(50) NOT NULL,"
                        + "[seq] int NOT NULL,"
                        + "[qty] decimal(18,2) NOT NULL,"
                        + "PRIMARY KEY ([lot_no], [seq]))";

                case DbEngine.MySql:
                    return "CREATE TABLE IF NOT EXISTS `waahdbltest`.`" + TableName + "` ("
                        + "`lot_no` varchar(50) NOT NULL,"
                        + "`seq` int NOT NULL,"
                        + "`qty` decimal(18,2) NOT NULL,"
                        + "PRIMARY KEY (`lot_no`, `seq`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return "BEGIN "
                        + "EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_smoke_composite\" ("
                        + "\"lot_no\" VARCHAR2(50) NOT NULL, "
                        + "\"seq\" NUMBER(10) NOT NULL, "
                        + "\"qty\" NUMBER(18,2) NOT NULL, "
                        + "CONSTRAINT pk_smoke_composite PRIMARY KEY (\"lot_no\", \"seq\"))';"
                        + "EXCEPTION WHEN OTHERS THEN "
                        + "IF SQLCODE != -955 THEN RAISE; END IF; "
                        + "END;";

                case DbEngine.Sqlite:
                    return "CREATE TABLE IF NOT EXISTS \"waahdbltest_smoke_composite\" ("
                        + "\"lot_no\" TEXT NOT NULL,"
                        + "\"seq\" INTEGER NOT NULL,"
                        + "\"qty\" REAL NOT NULL,"
                        + "PRIMARY KEY (\"lot_no\", \"seq\"))";

                default:
                    // PostgreSQL。
                    return "CREATE TABLE IF NOT EXISTS \"waahdbltest\".\"" + TableName + "\" ("
                        + "\"lot_no\" varchar(50) NOT NULL,"
                        + "\"seq\" int NOT NULL,"
                        + "\"qty\" numeric(18,2) NOT NULL,"
                        + "PRIMARY KEY (\"lot_no\", \"seq\"))";
            }
        }
    }
}
