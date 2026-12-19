namespace WaahDBL.Integration.Tests
{
    // 真库（SQL Server / PostgreSQL / MySQL）的冒烟测试**不在本工程**。
    //
    // 它们在 tests/WaahDBL.RealDb.Tests：
    //   · 引用三个驱动（Microsoft.Data.SqlClient / MySqlConnector / Npgsql）与三个 Provider；
    //   · 按 SQL 知识点分目录（01-Select/、02-Insert/、03-Update/、04-Delete/ …），
    //     引擎是方法参数：一条用例用 [RealDbTheory] 在三库各跑一遍；
    //   · 默认 Skip，配了 WAAHDBL_IT_MSSQL / _MYSQL / _PG（或仓库根的 .realdb.env）才跑。
    //
    // 两个工程的定位不要混：
    //   Integration.Tests  → SQLite 内存库，零凭据、默认运行，验 SQL 语义正确性（CI 永远绿）；
    //   RealDb.Tests       → 外部真库，验「同一句 LINQ 在三个引擎上返回相同的行与值」。
    //
    // 本文件此前是一个 [Fact(Skip = "需真库连接串")] 的空占位。真库测试落地后它就过时了 ——
    // 保留一个永远 Skip 的空 Fact 只会让人以为「真库测试还没做」，故改成这段说明。
}
