using System;
using WaahDBL;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 「稳定样本集」临时表 <c>waahdbltest.smoke_student</c>：建表 + 灌 6 行确定性种子。
    /// <para>
    /// <b>与 <see cref="RealDbScratch"/> 的差别：</b>后者「首次建表、之后 <c>DELETE FROM</c> 复用」，
    /// 自增序列不回退，所以 DML 用例一律不许写死 id；本类则<b>每条用例都 <c>DROP + CREATE</c></b>，
    /// 自增序列回到 1，于是「主键查询 <c>Id == 1</c>」「<c>Take(3)</c> 取到 1,2,3」这类
    /// 于是「主键 = 1」「Take(3) 取到 1,2,3」这类断言可以写死绝对值。
    /// </para>
    /// <para>
    /// <b>代价：</b>建表 DDL 在 Oracle / SQLite 上要做 schema 折叠（<c>waahdbltest_smoke_student</c>），
    /// 与 <see cref="RealDbTargets.Rel"/> 的折叠规则保持一致 —— 否则 ORM 引用的是
    /// <c>"waahdbltest_smoke_student"</c>，DDL 却建成了 <c>"waahdbltest"."smoke_student"</c>，报「表不存在」。
    /// </para>
    /// </summary>
    internal static class RealDbStudentScratch
    {
        /// <summary>表名（三库同名，Oracle / SQLite 折叠成 <c>waahdbltest_smoke_student</c>）。</summary>
        internal const string TableName = "smoke_student";

        /// <summary>重建表并灌入固定的 6 行种子 —— 每次调用都回到「全新表 + 稳定 id 1..6」。</summary>
        internal static void Recreate(DbEngine engine, WaahDBLContext db)
        {
            Drop(engine, db);
            db.Ado.ExecuteSql(CreateTableDdl(engine));
            Seed(engine, db);
        }

        /// <summary>删除表；表不存在时静默通过（各引擎的 <c>IF EXISTS</c> / <c>-942</c> 分支）。</summary>
        internal static void Drop(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(DropTableDdl(engine));
        }

        /// <summary>
        /// 6 行种子：覆盖「有值 / 空串 / NULL」「真 / 假」「升序 / 降序」「聚合端点」四类断言所需。
        /// <para>
        /// 行序即 id 序：1 Jack、2 Jackie、3 Tom、4 空串、5 NULL、6 Alice。
        /// 名字刻意让 <c>Contains("Jack")</c> 命中前两行，<c>Name != ""</c> 命中 1/2/3/6。
        /// </para>
        /// </summary>
        internal static void Seed(DbEngine engine, WaahDBLContext db)
        {
            Insert(db, "Jack", 20, 90.00m, true, new DateTime(2024, 1, 1, 10, 0, 0));
            Insert(db, "Jackie", 21, 80.00m, true, new DateTime(2024, 1, 2, 10, 0, 0));
            Insert(db, "Tom", 22, 70.00m, false, new DateTime(2024, 1, 3, 10, 0, 0));
            // ★ D187：Oracle 没有空字符串（'' 即 NULL），且写入侧现在会构建期/写入前否决。
            //   种子的意图是「这一行没有名字」，Oracle 上用 null 表达等价（读回来同样是 NULL，
            //   与改动前 4 号行在 Oracle 上的实际存储完全一致）。
            Insert(db, engine == DbEngine.Oracle ? null : "", 23, 60.00m, true, new DateTime(2024, 1, 4, 10, 0, 0));
            Insert(db, null, 24, 50.00m, false, new DateTime(2024, 1, 5, 10, 0, 0));
            Insert(db, "Alice", 25, 40.00m, true, new DateTime(2024, 1, 6, 10, 0, 0));
        }

        private static void Insert(WaahDBLContext db, string name, int age, decimal score, bool isActive, DateTime created)
        {
            db.InsertInto<Student>()
                .Columns(s => new { s.Name, s.Age, s.Score, s.IsActive, s.Created })
                .Values(new Student { Name = name, Age = age, Score = score, IsActive = isActive, Created = created })
                .Execute();
        }

        private static string DropTableDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`";

                case DbEngine.Oracle:
                    // 表不存在时 Oracle 抛 ORA-00942；PL/SQL 里吞掉这一种，其余照抛。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_student\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_smoke_student\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"";
            }
        }

        private static string CreateTableDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,"
                        + "[name] nvarchar(50) NULL,"
                        + "[age] int NOT NULL,"
                        + "[score] decimal(18,2) NOT NULL,"
                        + "[isactive] bit NOT NULL,"
                        + "[created] datetime NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` ("
                        + "`id` int NOT NULL AUTO_INCREMENT,"
                        + "`name` varchar(50) NULL,"
                        + "`age` int NOT NULL,"
                        + "`score` decimal(18,2) NOT NULL,"
                        + "`isactive` tinyint(1) NOT NULL,"
                        + "`created` datetime NOT NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    // 与 RealDbScratch 同一套：单用户布局、表名折叠、列名双引号小写。
                    return "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_smoke_student\" ("
                        + "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"name\" VARCHAR2(50) NULL, "
                        + "\"age\" NUMBER(10) NOT NULL, "
                        + "\"score\" NUMBER(18,2) NOT NULL, "
                        + "\"isactive\" NUMBER(1) NOT NULL, "
                        + "\"created\" TIMESTAMP NOT NULL)';"
                        + "EXCEPTION WHEN OTHERS THEN "
                        + "IF SQLCODE != -955 THEN RAISE; END IF; "
                        + "END;";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_smoke_student\" ("
                        + "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "\"name\" TEXT NULL,"
                        + "\"age\" INTEGER NOT NULL,"
                        + "\"score\" REAL NOT NULL,"
                        + "\"isactive\" INTEGER NOT NULL,"
                        + "\"created\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" ("
                        + "\"id\" int GENERATED BY DEFAULT AS IDENTITY,"
                        + "\"name\" varchar(50) NULL,"
                        + "\"age\" int NOT NULL,"
                        + "\"score\" numeric(18,2) NOT NULL,"
                        + "\"isactive\" boolean NOT NULL,"
                        + "\"created\" timestamp NOT NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }
    }
}
