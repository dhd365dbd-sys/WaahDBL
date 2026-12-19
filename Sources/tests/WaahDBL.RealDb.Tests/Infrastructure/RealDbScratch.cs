using System;
using WaahDBL;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 真库测试专用的临时表 <c>waahdbltest.smoke_scratch</c>。
    /// <para>
    /// 用途：DML 与 OUTPUT/RETURNING 用例需要一张<b>干净的、可随意重建</b>的表，
    /// 而 AdventureWorks 的业务表有计算列、外键、CHECK，拿来做 INSERT 会被约束挡住 ——
    /// 测出来的是「约束生效」，不是「ORM 生成的 DML 对不对」。
    /// </para>
    /// <para>
    /// <b>边界</b>：只碰 <c>waahdbltest.smoke_scratch</c> 这一张表，建之前先 DROP、用完再 DROP，
    /// 绝不在库里留下任何其他改动。AdventureWorks 的真实表（<c>person.person</c> /
    /// <c>production.product</c> / <c>sales.salesorder*</c>）在本工程里<b>只被 SELECT 读</b>，
    /// 一次 INSERT / UPDATE / DELETE 都没有 —— DML 全部落在这张测试自建表上。
    /// </para>
    /// <para>
    /// <b>每条 DML 用例的固定生命周期</b>（这就是「先清空、再准备、再执行」的落地形态）：
    /// <list type="number">
    /// <item><see cref="Recreate"/>：<c>DROP TABLE IF EXISTS</c> + <c>CREATE TABLE</c> ——
    /// 不管上次跑崩留下什么残骸、自增序列跑到几，这一步之后都是<b>全新的空表</b>，
    /// 所以用例可以无限次重跑，且黄金值（id 从 1 开始）永远稳定；</item>
    /// <item>灌种子数据（<c>SeedTwoRows</c> 等）—— 用例自己的前置状态；</item>
    /// <item>执行正向 DML + 读回断言 + 逆向 DML + 读回自证；</item>
    /// <item><c>finally { <see cref="Drop"/> }</c>：即使断言抛异常也执行，
    /// 保证不给库里留垃圾。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 之所以第 1 步用「DROP + CREATE」而不是「DELETE FROM」，是因为后者不重置自增序列：
    /// SQL Server 的 <c>IDENTITY</c>、MySQL 的 <c>AUTO_INCREMENT</c> 都不会因为删光行而回到 1，
    /// 于是第二次跑时 id 从 3、4 开始，写死 id 的断言就红了。重建表才是真正的「清空」。
    /// </para>
    /// </summary>
    internal static class RealDbScratch
    {
        /// <summary>
        /// 表名（三库同名，但落在各自的 <c>waahdbltest</c> schema 里）。
        /// <para>
        /// <b>命名约束：必须以 <c>smoke</c> 开头。</b> 库指纹（<see cref="RealDbTargets.AssertFingerprint"/>）
        /// 用 <c>NOT LIKE 'smoke%'</c> 把测试自建表排除在「71 张业务表」的统计之外。
        /// 新增临时表若取了别的名字（<c>tmp_x</c> / <c>test_y</c>），指纹用例就会在并行时偶发数多一张表 ——
        /// 那个红只出现在跑整个解决方案时，极难定位。
        /// </para>
        /// </summary>
        internal const string TableName = "smoke_scratch";

        /// <summary>按方言引用该表：<c>[waahdbltest].[smoke_scratch]</c> 等。</summary>
        internal static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        /// <summary>
        /// <b>确保表存在</b>：不存在才 <c>CREATE</c>，已存在则什么都不做。
        /// <para>
        /// 这是「提前准备好数据表」的落地：表结构是<b>一次性</b>资产，跨用例、跨次运行复用。
        /// 建表用的是 <c>IF NOT EXISTS</c> 语义 —— 三家都支持（SQL Server 2016+ 的
        /// <c>DROP TABLE IF EXISTS</c> / MySQL 的 <c>CREATE TABLE IF NOT EXISTS</c> /
        /// PostgreSQL 的 <c>CREATE TABLE IF NOT EXISTS</c>），所以这里用「尝试创建、忽略已存在」。
        /// </para>
        /// </summary>
        internal static void EnsureExists(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(CreateTableDdl(engine, ifNotExists: true));
        }

        /// <summary>
        /// <b>清空表数据</b>（<c>DELETE FROM</c>，<b>不</b>重建表、<b>不</b>重置自增序列）。
        /// <para>
        /// 为什么不是 TRUNCATE / DROP+CREATE：用户要求「表提前准备好、存在则清空数据」。
        /// TRUNCATE 在三家都会重置自增序列，等于悄悄把「数据清空」升级成「结构重建」；
        /// DROP+CREATE 更是直接连表一起重来。只有 <c>DELETE FROM</c> 是纯粹的「清数据」。
        /// </para>
        /// <para>
        /// <b>代价与对策</b>：<c>DELETE FROM</c> 不回退自增序列，第二次跑 id 从 3、4 起。
        /// 因此<b>所有 DML 用例的断言都不得依赖 id 的绝对值</b>（不得写死「id == 1」），
        /// 要么先读回实际 id 再断言，要么按业务键（<c>name</c>）定位。
        /// 这个约束写进 <see cref="DmlRoundTrip"/> 的注释，由它统一兜底。
        /// </para>
        /// </summary>
        internal static void Clear(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DELETE FROM " + Rel(engine));
        }

        /// <summary>
        /// 三份 DDL 各写一遍是<b>故意的</b>：<c>bit</c> / <c>tinyint(1)</c> / <c>boolean</c> 与
        /// 自增列（<c>IDENTITY</c> / <c>AUTO_INCREMENT</c> / <c>GENERATED … AS IDENTITY</c>）
        /// 没有共同写法 —— 这是引擎差异本身，不是 ORM 能抹平的东西。
        /// </summary>
        /// <param name="ifNotExists">为 true 时用「若不存在才建」的幂等写法（供 <see cref="EnsureExists"/> 用）。</param>
        private static string CreateTableDdl(DbEngine engine, bool ifNotExists = false)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return (ifNotExists
                            ? "IF NOT EXISTS (SELECT * FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.name = '" + TableName + "' AND s.name = '" + RealDbTargets.TestSchema + "') "
                            : "")
                        + "CREATE TABLE [waahdbltest].[" + TableName + "] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,"
                        + "[name] nvarchar(50) NULL,"
                        + "[qty] decimal(18,2) NOT NULL,"
                        + "[flag] bit NOT NULL,"
                        + "[created] datetime NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE "
                        + (ifNotExists ? "IF NOT EXISTS " : "")
                        + "`waahdbltest`.`" + TableName + "` ("
                        + "`id` int NOT NULL AUTO_INCREMENT,"
                        + "`name` varchar(50) NULL,"
                        + "`qty` decimal(18,2) NOT NULL,"
                        + "`flag` tinyint(1) NOT NULL,"
                        + "`created` datetime NOT NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    // Oracle 21c：GENERATED BY DEFAULT AS IDENTITY、NUMBER(1) 当布尔、
                    // TIMESTAMP 当时间、VARCHAR2 当字符串。无 IF NOT EXISTS，靠 PL/SQL 幂等。
                    // 单用户布局：表名折叠为 waahdbltest_smoke_scratch（双引号小写，与灌数据时的命名一致）。
                    // ★ 列名同样必须用双引号小写：ORM 渲染列名走 QuoteIdentifier（"qty" 小写带引号），
                    // 而 Oracle 裸写标识符会转大写（QTY）—— 裸写建表会与 ORM 的小写引用失配
                    // （ORA-00904 标识符无效）。这与表名折叠（"waahdbltest_smoke_scratch" 小写）同一原则。
                    return "BEGIN "
                        + "EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_smoke_scratch\" ("
                        + "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"name\" VARCHAR2(50) NULL, "
                        + "\"qty\" NUMBER(18,2) NOT NULL, "
                        + "\"flag\" NUMBER(1) NOT NULL, "
                        + "\"created\" TIMESTAMP NOT NULL)';"
                        + "EXCEPTION WHEN OTHERS THEN "
                        + "IF SQLCODE != -955 THEN RAISE; END IF; "
                        + "END;";

                case DbEngine.Sqlite:
                    // SQLite 无 schema 层：表名折叠为 waahdbltest_smoke_scratch。动态类型，靠亲和性：
                    // INTEGER 自增（INTEGER PRIMARY KEY 即 rowid 别名）、TEXT 当字符串、
                    // REAL 当小数、INTEGER 0/1 当布尔（无原生 boolean 存储）。
                    return "CREATE TABLE "
                        + (ifNotExists ? "IF NOT EXISTS " : "")
                        + "\"waahdbltest_smoke_scratch\" ("
                        + "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "\"name\" TEXT NULL,"
                        + "\"qty\" REAL NOT NULL,"
                        + "\"flag\" INTEGER NOT NULL,"
                        + "\"created\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE "
                        + (ifNotExists ? "IF NOT EXISTS " : "")
                        + "\"waahdbltest\".\"" + TableName + "\" ("
                        + "\"id\" int GENERATED BY DEFAULT AS IDENTITY,"
                        + "\"name\" varchar(50) NULL,"
                        + "\"qty\" numeric(18,2) NOT NULL,"
                        + "\"flag\" boolean NOT NULL,"
                        + "\"created\" timestamp NOT NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }
    }
}
