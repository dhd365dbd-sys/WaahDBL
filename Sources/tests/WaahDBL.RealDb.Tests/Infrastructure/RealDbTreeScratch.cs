using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>BOM 树表的行类型（物理表）。</summary>
    [Table("smoke_bom", Schema = RealDbTargets.TestSchema)]
    public class BomTable
    {
        // ★ 必须显式写 Name：DDL 建的是小写 "id"。不写则按属性名 "Id" 渲染，
        //   PG / Oracle 会报「字段 b.Id 不存在」（它们大小写敏感），SQL Server 因不区分大小写而「侥幸」通过。
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>父节点；根为 NULL —— 递归 CTE 的锚点条件。</summary>
        [Column(Name = "parent_id")]
        public int? ParentId { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>
    /// 递归 CTE 的「行类型」（不是物理表）：CTE 投影出的三列。
    /// <para>
    /// <b>为什么要与 <see cref="BomTable"/> 分开</b>：CTE 的锚点列集必须与行类型的成员数一致
    /// （列集少了、多了都在构建期抛）。物理表有 4 列、CTE 只投影 3 列（<c>Name</c> 承载路径串、
    /// <c>Level</c> 是算出来的），故必须用独立的行类型，不能复用实体。
    /// </para>
    /// <para>
    /// <b>★ 不要给这些属性加 [Column(Name = …)]</b>：CTE 的列名来自<b>投影别名</b>（即属性名
    /// <c>Id</c> / <c>Name</c> / <c>Level</c>）。若这里映射成 <c>name</c> / <c>level</c>，
    /// 消费端就会去找 <c>"x"."level"</c>，而 CTE 实际列叫 <c>"Level"</c> ——
    /// PG/Oracle 报「列不存在」，MySQL 因隐式类型转换报 <c>Truncated incorrect DOUBLE value</c>，
    /// SQLite 则静默读到错位的值（实测 Level 读成 0）。只有 SQL Server 不区分大小写会「侥幸」通过。
    /// </para>
    /// </summary>
    public class BomCteRow
    {
        public int Id { get; set; }

        /// <summary>层级，根 = 1。</summary>
        public int Level { get; set; }
    }

    /// <summary>
    /// <b>BOM 树 scratch</b>：给递归 CTE 提供真实的层级数据。
    /// <para>
    /// 树形（4 层、7 个节点）：
    /// <code>
    /// 1 root
    /// ├── 2 A
    /// │   ├── 4 A1
    /// │   │   └── 7 A1a
    /// │   └── 5 A2
    /// └── 3 B
    ///     └── 6 B1
    /// </code>
    /// 从 1 出发递归应得 <b>7 行</b>、层级 1/2/3/4 分别是 1/2/3/1 个 —— 层级分布本身就能验证
    /// 「递归真的逐层展开」而不是「一层 JOIN 冒充」。
    /// </para>
    /// </summary>
    internal static class RealDbTreeScratch
    {
        /// <summary>表名（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_bom</c>）。</summary>
        internal const string TableName = "smoke_bom";

        internal static void Recreate(DbEngine engine, WaahDBLContext db)
        {
            Drop(engine, db);
            db.Ado.ExecuteSql(CreateDdl(engine));
            Seed(db);
        }

        internal static void Drop(DbEngine engine, WaahDBLContext db)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                    break;

                case DbEngine.MySql:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                    break;

                case DbEngine.Oracle:
                    // ORA-00942 = 表或视图不存在；其余错误照抛。
                    db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                    break;

                case DbEngine.Sqlite:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\"");
                    break;

                default:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                    break;
            }
        }

        private static void Seed(WaahDBLContext db)
        {
            Insert(db, 1, null, "root", 1);
            Insert(db, 2, 1, "A", 2);
            Insert(db, 3, 1, "B", 3);
            Insert(db, 4, 2, "A1", 4);
            Insert(db, 5, 2, "A2", 5);
            Insert(db, 6, 3, "B1", 6);
            Insert(db, 7, 4, "A1a", 7);
        }

        private static void Insert(WaahDBLContext db, int id, int? parentId, string name, int qty)
        {
            // 用裸 SQL 插入：种子的 id 是**显式控制**的（递归树的形状靠它），
            // 不能依赖自增；而 ORM 的 Insert 对自增列有构建期守卫（G2）。
            string parent = parentId.HasValue
                ? parentId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "NULL";

            db.Ado.ExecuteSql(
                "INSERT INTO " + QualifiedTable(db) + " (" + Col(db, "id") + ", " + Col(db, "parent_id")
                + ", " + Col(db, "name") + ", " + Col(db, "qty") + ") VALUES ("
                + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " + parent + ", '"
                + name + "', " + qty.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
        }

        private static string QualifiedTable(WaahDBLContext db)
        {
            string schema = db.Dialect.Name;
            // Oracle / SQLite 的 waahdbltest_smoke_bom 折叠形态（与 RealDbJoinScratch 的约定一致）。
            if (schema == "Oracle" || schema == "Sqlite")
            {
                return db.Dialect.QuoteIdentifier("waahdbltest_" + TableName);
            }

            return db.Dialect.QuoteIdentifier(RealDbTargets.TestSchema) + "." + db.Dialect.QuoteIdentifier(TableName);
        }

        private static string Col(WaahDBLContext db, string name)
        {
            return db.Dialect.QuoteIdentifier(name);
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ("
                        + "[id] int NOT NULL PRIMARY KEY,"
                        + "[parent_id] int NULL,"
                        + "[name] nvarchar(50) NOT NULL,"
                        + "[qty] int NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` ("
                        + "`id` int NOT NULL,"
                        + "`parent_id` int NULL,"
                        + "`name` varchar(50) NOT NULL,"
                        + "`qty` int NOT NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" ("
                        + "\"id\" NUMBER(10) NOT NULL PRIMARY KEY, "
                        + "\"parent_id\" NUMBER(10) NULL, "
                        + "\"name\" VARCHAR2(50) NOT NULL, "
                        + "\"qty\" NUMBER(10) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" ("
                        + "\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + "\"parent_id\" INTEGER NULL,"
                        + "\"name\" TEXT NOT NULL,"
                        + "\"qty\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" ("
                        + "\"id\" int NOT NULL,"
                        + "\"parent_id\" int NULL,"
                        + "\"name\" varchar(50) NOT NULL,"
                        + "\"qty\" int NOT NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }
    }
}
