using System;
using WaahDBL;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 连接用例的三张临时表（<c>waahdbltest.smoke_customer</c> /
    /// <c>waahdbltest.smoke_order</c> / <c>waahdbltest.smoke_orderitem</c>）：建表 + 灌确定性种子。
    /// <para>
    /// <b>与 <see cref="RealDbStudentScratch"/> 同一套路：</b>每条用例 <c>DROP + CREATE</c>，
    /// 自增序列回到 1，于是「订单 1 的两个明细」「客户 4 没有订单」这类<b>按 id 写死的断言</b>
    /// 才能逐条复现，不受前一用例插入量影响。
    /// </para>
    /// <para>
    /// <b>种子刻意留了三个「洞」</b>，这是联表用例的价值所在：
    /// <list type="number">
    /// <item><b>客户 4（Dave）没有任何订单</b> ⇒ <c>Customer LEFT JOIN Order</c> 会多出一行
    /// <c>order.* = NULL</c>，而 <c>INNER JOIN</c> 不会有；</item>
    /// <item><b>订单 6 指向不存在的客户 99</b> ⇒ 反向印证同一个区别（INNER 丢掉、LEFT 保留），
    /// 且丢掉的是<b>另一边</b>的行 —— 只验一侧抓不到「左右写反」；</item>
    /// <item><b>订单 5、6 没有明细</b> ⇒ 三表 LEFT JOIN 会保留订单行、明细列全 NULL，
    /// 三表 INNER JOIN 则只剩有明细的 6 行。</item>
    /// </list>
    /// 没有这三个洞，「JOIN 写成逗号」或「LEFT 误写成 INNER」都能通过断言。
    /// </para>
    /// </summary>
    internal static class RealDbJoinScratch
    {
        /// <summary>客户表名（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_customer</c>）。</summary>
        internal const string CustomerTable = "smoke_customer";

        /// <summary>订单表名。</summary>
        internal const string OrderTable = "smoke_order";

        /// <summary>明细表名。</summary>
        internal const string OrderItemTable = "smoke_orderitem";

        /// <summary>重建三张表并灌入固定种子 —— 每次调用都回到「全新表 + 稳定 id」。</summary>
        internal static void Recreate(DbEngine engine, WaahDBLContext db)
        {
            Drop(engine, db);
            db.Ado.ExecuteSql(CreateCustomerDdl(engine));
            db.Ado.ExecuteSql(CreateOrderDdl(engine));
            db.Ado.ExecuteSql(CreateOrderItemDdl(engine));
            Seed(db);
        }

        /// <summary>
        /// 删除三张表；表不存在时静默通过。
        /// <para>先删明细、再删订单、最后删客户 —— 虽然<b>没有建外键</b>（种子里那条悬空外键正是为此），
        /// 但保持「子表先删」的顺序，将来若有人补上外键约束也不会因此失败。</para>
        /// </summary>
        internal static void Drop(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(DropDdl(engine, OrderItemTable));
            db.Ado.ExecuteSql(DropDdl(engine, OrderTable));
            db.Ado.ExecuteSql(DropDdl(engine, CustomerTable));
        }

        /// <summary>
        /// 种子数据（4 客户 / 6 订单 / 6 明细）。详见类注释里的「三个洞」。
        /// <para>
        /// 金额与数量刻意取整数，使得 <c>SUM / AVG</c> 的期望值可以手算写死，
        /// 不必在断言里再跑一遍同样的聚合（那样两条错会互相抵消）。
        /// </para>
        /// </summary>
        internal static void Seed(WaahDBLContext db)
        {
            // 客户 4（Dave）没有订单；David 的 city 为 NULL。
            InsertCustomer(db, "Alice", "Beijing");
            InsertCustomer(db, "Bob", "Shanghai");
            InsertCustomer(db, "Carol", "Guangzhou");
            InsertCustomer(db, "Dave", null);

            // 订单 1、2 属 Alice；3、4 属 Bob；5 属 Carol；6 指向不存在的客户 99。
            InsertOrder(db, 1, "ORD-001", 100.00m, "PAID");
            InsertOrder(db, 1, "ORD-002", 200.00m, "NEW");
            InsertOrder(db, 2, "ORD-003", 300.00m, "PAID");
            InsertOrder(db, 2, "ORD-004", 400.00m, "PAID");
            InsertOrder(db, 3, "ORD-005", 50.00m, "NEW");
            InsertOrder(db, 99, "ORD-006", 25.00m, "NEW");

            // 明细：订单 1 两条、2 一条、3 一条、4 两条；订单 5、6 没有明细。
            InsertItem(db, 1, "Apple", 10.00m, 2);
            InsertItem(db, 1, "Banana", 15.00m, 1);
            InsertItem(db, 2, "Apple", 10.00m, 3);
            InsertItem(db, 3, "Cherry", 50.00m, 2);
            InsertItem(db, 4, "Cherry", 50.00m, 1);
            InsertItem(db, 4, "Durian", 80.00m, 1);
        }

        private static void InsertCustomer(WaahDBLContext db, string name, string city)
        {
            db.InsertInto<Customer>()
                .Columns(c => new { c.Name, c.City })
                .Values(new Customer { Name = name, City = city })
                .Execute();
        }

        private static void InsertOrder(
            WaahDBLContext db, int customerId, string orderNo, decimal amount, string status)
        {
            db.InsertInto<ShopOrder>()
                .Columns(o => new { o.CustomerId, o.OrderNo, o.Amount, o.Status })
                .Values(new ShopOrder { CustomerId = customerId, OrderNo = orderNo, Amount = amount, Status = status })
                .Execute();
        }

        private static void InsertItem(
            WaahDBLContext db, int orderId, string productName, decimal price, int qty)
        {
            db.InsertInto<OrderItem>()
                .Columns(i => new { i.OrderId, i.ProductName, i.Price, i.Qty })
                .Values(new OrderItem { OrderId = orderId, ProductName = productName, Price = price, Qty = qty })
                .Execute();
        }

        /// <summary>按方言生成 <c>DROP TABLE</c>；表不存在时吞掉「对象不存在」这一种错误码。</summary>
        private static string DropDdl(DbEngine engine, string table)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[" + table + "]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`" + table + "`";

                case DbEngine.Oracle:
                    // ORA-00942 = 表或视图不存在；其余错误照抛（不能把「没权限」当「表不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + table + "\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_" + table + "\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + table + "\"";
            }
        }

        private static string CreateCustomerDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + CustomerTable + "] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,"
                        + "[name] nvarchar(50) NOT NULL,"
                        + "[city] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + CustomerTable + "` ("
                        + "`id` int NOT NULL AUTO_INCREMENT,"
                        + "`name` varchar(50) NOT NULL,"
                        + "`city` varchar(50) NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return OracleCreate(
                        CustomerTable,
                        "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"name\" VARCHAR2(50) NOT NULL, "
                        + "\"city\" VARCHAR2(50) NULL");

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + CustomerTable + "\" ("
                        + "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "\"name\" TEXT NOT NULL,"
                        + "\"city\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + CustomerTable + "\" ("
                        + "\"id\" int GENERATED BY DEFAULT AS IDENTITY,"
                        + "\"name\" varchar(50) NOT NULL,"
                        + "\"city\" varchar(50) NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }

        private static string CreateOrderDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + OrderTable + "] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,"
                        + "[customerid] int NOT NULL,"
                        + "[orderno] nvarchar(20) NOT NULL,"
                        + "[amount] decimal(18,2) NOT NULL,"
                        + "[status] nvarchar(10) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + OrderTable + "` ("
                        + "`id` int NOT NULL AUTO_INCREMENT,"
                        + "`customerid` int NOT NULL,"
                        + "`orderno` varchar(20) NOT NULL,"
                        + "`amount` decimal(18,2) NOT NULL,"
                        + "`status` varchar(10) NOT NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return OracleCreate(
                        OrderTable,
                        "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"customerid\" NUMBER(10) NOT NULL, "
                        + "\"orderno\" VARCHAR2(20) NOT NULL, "
                        + "\"amount\" NUMBER(18,2) NOT NULL, "
                        + "\"status\" VARCHAR2(10) NOT NULL");

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + OrderTable + "\" ("
                        + "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "\"customerid\" INTEGER NOT NULL,"
                        + "\"orderno\" TEXT NOT NULL,"
                        + "\"amount\" REAL NOT NULL,"
                        + "\"status\" TEXT NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + OrderTable + "\" ("
                        + "\"id\" int GENERATED BY DEFAULT AS IDENTITY,"
                        + "\"customerid\" int NOT NULL,"
                        + "\"orderno\" varchar(20) NOT NULL,"
                        + "\"amount\" numeric(18,2) NOT NULL,"
                        + "\"status\" varchar(10) NOT NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }

        private static string CreateOrderItemDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + OrderItemTable + "] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,"
                        + "[orderid] int NOT NULL,"
                        + "[productname] nvarchar(50) NOT NULL,"
                        + "[price] decimal(18,2) NOT NULL,"
                        + "[qty] int NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + OrderItemTable + "` ("
                        + "`id` int NOT NULL AUTO_INCREMENT,"
                        + "`orderid` int NOT NULL,"
                        + "`productname` varchar(50) NOT NULL,"
                        + "`price` decimal(18,2) NOT NULL,"
                        + "`qty` int NOT NULL,"
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return OracleCreate(
                        OrderItemTable,
                        "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"orderid\" NUMBER(10) NOT NULL, "
                        + "\"productname\" VARCHAR2(50) NOT NULL, "
                        + "\"price\" NUMBER(18,2) NOT NULL, "
                        + "\"qty\" NUMBER(10) NOT NULL");

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + OrderItemTable + "\" ("
                        + "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "\"orderid\" INTEGER NOT NULL,"
                        + "\"productname\" TEXT NOT NULL,"
                        + "\"price\" REAL NOT NULL,"
                        + "\"qty\" INTEGER NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + OrderItemTable + "\" ("
                        + "\"id\" int GENERATED BY DEFAULT AS IDENTITY,"
                        + "\"orderid\" int NOT NULL,"
                        + "\"productname\" varchar(50) NOT NULL,"
                        + "\"price\" numeric(18,2) NOT NULL,"
                        + "\"qty\" int NOT NULL,"
                        + "PRIMARY KEY (\"id\"))";
            }
        }

        /// <summary>
        /// Oracle 的建表要包在 PL/SQL 块里才能「已存在就跳过」（ORA-00955）。
        /// <para>Oracle 单用户布局下 schema 折叠进表名，列名用双引号小写 —— 与 <c>[Column(Name = "id")]</c> 对应。</para>
        /// </summary>
        private static string OracleCreate(string table, string columns)
        {
            return "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_" + table + "\" (" + columns + ")';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;";
        }
    }
}
