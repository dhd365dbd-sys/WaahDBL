using System;
using WaahDBL;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 四张<b>测试自建</b>业务表的建表与种子数据（<c>waahdbltest.smoke_person</c> /
    /// <c>waahdbltest.smoke_order_header</c> / <c>waahdbltest.smoke_order_detail</c> / <c>waahdbltest.smoke_product</c>）。
    /// <para>
    /// <b>为什么必须自建</b>：原先这些用例读的是第三方示例库（AdventureWorks）的
    /// <c>person.person</c>（19,972 行）/ <c>sales.salesorderheader</c>（31,465 行）/
    /// <c>production.product</c>（504 行）。那带来两个问题：
    /// </para>
    /// <list type="number">
    /// <item><b>环境依赖</b>：换台机器、换个版本的示例库，行数与数据分布一变，断言全红 ——
    /// 而这些断言本意是验 ORM，不是验示例库的版本。</item>
    /// <item><b>期望值不可推导</b>：<c>Assert.Equal(19972L, …)</c> 这种数字只能「跑一遍抄回来」，
    /// 抄回来的就包括当时的 bug；而且读者无法判断它对不对。</item>
    /// </list>
    /// <para>
    /// 自建之后流程变成用户要求的那四步：<b>建表 → 灌固定种子（准备验证数据）→ 执行被测操作
    /// → 对比可手工推导的期望值</b>。数据量小（12 / 12 / 24 / 12 行），但**语义特征一个不少**：
    /// NULL 列、布尔列真/假、可去重的多值、4 位小数、复合主键、18 位整数主键。
    /// </para>
    /// <para>
    /// <b>命名约束：一律以 <c>smoke</c> 开头。</b> 库指纹（<see cref="RealDbTargets.AssertFingerprint"/>）
    /// 用 <c>NOT LIKE 'smoke%'</c> 把它们排除在「业务表」统计之外；取别的名字会让指纹在并行跑时偶发数多一张表。
    /// </para>
    /// <para>
    /// <b>生命周期</b>：<see cref="EnsureAll"/>（不存在才建）→ <see cref="Seed"/>（先清空再灌）→
    /// 用例执行 → 下次 <see cref="Seed"/> 又会清空。四张表跨用例复用，不做 DROP / CREATE 重建
    /// （主键是显式的业务 id，不依赖自增序列，所以无需清理序列状态）。
    /// </para>
    /// </summary>
    internal static class RealDbBusinessScratch
    {
        /// <summary>人员表（12 行）。<c>title</c> 10 个 NULL / 2 个有值；<c>firstname</c> 含 <c>Rob</c> 3 行；<c>lastname</c>=<c>Adams</c> 2 行。</summary>
        internal const string PersonTable = "smoke_person";

        /// <summary>订单头（12 行）。<c>onlineorderflag</c> 前 8 行真、后 4 行假。</summary>
        internal const string OrderHeaderTable = "smoke_order_header";

        /// <summary>订单明细（24 行 = 12 单 × 2 行）。复合主键 <c>(salesorderid, salesorderdetailid)</c>。</summary>
        internal const string OrderDetailTable = "smoke_order_detail";

        /// <summary>产品（12 行）。<c>color</c> 去重后 5 个值（NULL + Black + Silver + Blue + Red）。</summary>
        internal const string ProductTable = "smoke_product";

        // ─────────────────────────── 建表 ───────────────────────────

        /// <summary>
        /// 确保四张表都存在（已存在则不动）。建表语是<b>幂等</b>的，可重复调用。
        /// </summary>
        /// <param name="engine">目标引擎。</param>
        /// <param name="db">上下文（只用它的 Ado 出口跑 DDL）。</param>
        internal static void EnsureAll(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql(Ddl(engine, PersonTable, PersonColumns(engine)));
            db.Ado.ExecuteSql(Ddl(engine, OrderHeaderTable, OrderHeaderColumns(engine)));
            db.Ado.ExecuteSql(Ddl(engine, OrderDetailTable, OrderDetailColumns(engine)));
            db.Ado.ExecuteSql(Ddl(engine, ProductTable, ProductColumns(engine)));
        }

        // ─────────────────────────── 种子 ───────────────────────────

        /// <summary>
        /// 清空并灌入四张表的固定种子。<b>每次调用后的库状态完全相同</b>（数据见本类注释）。
        /// </summary>
        /// <param name="engine">目标引擎。</param>
        /// <param name="db">上下文。</param>
        internal static void Seed(DbEngine engine, WaahDBLContext db)
        {
            EnsureAll(engine, db);
            Clear(engine, db);

            SeedPerson(db);
            SeedProduct(db);
            SeedOrderHeader(db);
            SeedOrderDetail(db);
        }

        /// <summary>清空四张表（先明细后主表，虽然本例没有外键约束，顺序仍按依赖来）。</summary>
        /// <param name="engine">目标引擎。</param>
        /// <param name="db">上下文。</param>
        internal static void Clear(DbEngine engine, WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DELETE FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, OrderDetailTable));
            db.Ado.ExecuteSql("DELETE FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, OrderHeaderTable));
            db.Ado.ExecuteSql("DELETE FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, ProductTable));
            db.Ado.ExecuteSql("DELETE FROM " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, PersonTable));
        }

        /// <summary>
        /// 人员 12 行。期望值靠这张表可手工推导：
        /// <list type="bullet">
        /// <item>总行数 <b>12</b>；<c>persontype</c>：EM <b>8</b> 行（id 1–8）、IN <b>4</b> 行（id 9–12）；</item>
        /// <item><c>title</c> 非 NULL <b>2</b>（id 1、2）、NULL <b>10</b>；</item>
        /// <item><c>firstname</c> 含 <c>Rob</c>：<b>3、4、12</b>（Roberto / Rob / Rob）；</item>
        /// <item><c>lastname</c> = <c>Adams</c>：<b>2、7</b>；</item>
        /// <item><c>namestyle</c> 为真只有 <b>7</b>；<c>emailpromotion</c>：0 → 7 行、1 → 3 行、2 → 2 行。</item>
        /// </list>
        /// </summary>
        private static void SeedPerson(WaahDBLContext db)
        {
            DateTime baseDate = new DateTime(2020, 1, 15, 0, 0, 0, DateTimeKind.Unspecified);

            db.InsertInto<Person>()
                .Values(new Person[]
                {
                    NewPerson(1, "Mr.", "Ken", "J", "Sánchez", null, 0, baseDate),
                    NewPerson(2, "Ms.", "Terri", "Lee", "Adams", null, 1, baseDate.AddMonths(1)),
                    NewPerson(3, null, "Roberto", null, "Tamburello", null, 0, baseDate.AddMonths(2)),
                    NewPerson(4, null, "Rob", null, "Walters", null, 0, baseDate.AddMonths(3)),
                    NewPerson(5, null, "Gail", "A", "Erickson", null, 2, baseDate.AddMonths(4)),
                    NewPerson(6, null, "Jossef", "H", "Goldberg", null, 0, baseDate.AddMonths(5)),
                    NewPerson(7, null, "Dylan", "A", "Adams", null, 0, baseDate.AddMonths(6)),
                    NewPerson(8, null, "Diane", "L", "Margheim", null, 1, baseDate.AddMonths(7)),
                    NewPerson(9, null, "Gigi", null, "Matthew", null, 2, baseDate.AddMonths(8)),
                    NewPerson(10, null, "Michael", null, "Raheem", null, 0, baseDate.AddMonths(9)),
                    NewPerson(11, null, "Ovidiu", null, "Cracium", null, 1, baseDate.AddMonths(10)),
                    NewPerson(12, null, "Rob", null, "Miller", null, 0, baseDate.AddMonths(11))
                })
                .Execute();
        }

        private static Person NewPerson(
            int id, string title, string firstName, string middleName, string lastName,
            string suffix, int emailPromotion, DateTime modifiedDate)
        {
            return new Person
            {
                BusinessEntityId = id,
                // 8 行 EM / 4 行 IN：让「按类型分组 + HAVING 阈值」有区分度。
                PersonType = id <= 8 ? "EM" : "IN",
                NameStyle = id == 7,
                Title = title,
                FirstName = firstName,
                MiddleName = middleName,
                LastName = lastName,
                Suffix = suffix,
                EmailPromotion = emailPromotion,
                ModifiedDate = modifiedDate
            };
        }

        /// <summary>
        /// 产品 12 行。<c>color</c> 去重后 <b>5</b> 个（NULL / Black / Silver / Blue / Red）；
        /// <c>listprice</c> ≥ 1000 的只有 <b>1、2</b>（1000 / 1500），其余是 0 / 2.29 / 12 / 18.5 ⇒ CASE 分档只有这两行是 H；
        /// <c>BETWEEN 10 AND 20</c> 恰好命中 <b>320、321</b>（12 / 18.5）。
        /// </summary>
        private static void SeedProduct(WaahDBLContext db)
        {
            DateTime sellStart = new DateTime(2011, 5, 31, 0, 0, 0, DateTimeKind.Unspecified);
            DateTime modified = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

            db.InsertInto<Product>()
                .Values(new Product[]
                {
                    NewProduct(1, "Adjustable Race", "AR-5381", false, true, null, 1000, 750, 0.0000m, 1000.0000m, sellStart, modified),
                    NewProduct(2, "Bearing Ball", "BA-8327", false, true, null, 1000, 750, 0.0000m, 1500.0000m, sellStart, modified),
                    NewProduct(3, "BB Ball Bearing", "BE-2349", true, false, null, 800, 500, 1.8660m, 2.2900m, sellStart, modified),
                    NewProduct(4, "Headset Ball Bearings", "BE-2908", true, false, null, 800, 500, 1.8660m, 2.2900m, sellStart, modified),
                    NewProduct(316, "Blade", "BL-2036", true, false, "Black", 800, 500, 0.0000m, 0.0000m, sellStart, modified),
                    NewProduct(317, "LL Crankarm", "CA-5965", true, false, "Black", 500, 300, 0.0000m, 0.0000m, sellStart, modified),
                    NewProduct(318, "ML Crankarm", "CA-6738", true, false, "Black", 500, 300, 0.0000m, 0.0000m, sellStart, modified),
                    NewProduct(319, "HL Crankarm", "CA-7457", true, false, "Black", 500, 300, 0.0000m, 0.0000m, sellStart, modified),
                    NewProduct(320, "Chainring Bolts", "CB-2903", true, false, "Silver", 1000, 750, 0.0000m, 12.0000m, sellStart, modified),
                    NewProduct(321, "Chainring Nut", "CN-6137", true, false, "Silver", 1000, 750, 0.0000m, 18.5000m, sellStart, modified),
                    NewProduct(322, "Chainring", "CR-7833", true, false, "Blue", 1000, 750, 0.0000m, 0.0000m, sellStart, modified),
                    NewProduct(323, "Crown Race", "CR-9981", true, false, "Red", 1000, 750, 0.0000m, 0.0000m, sellStart, modified)
                })
                .Execute();
        }

        private static Product NewProduct(
            int id, string name, string number, bool makeFlag, bool finishedGoods, string color,
            short safetyStock, short reorderPoint, decimal standardCost, decimal listPrice,
            DateTime sellStart, DateTime modified)
        {
            return new Product
            {
                ProductId = id,
                Name = name,
                ProductNumber = number,
                MakeFlag = makeFlag,
                FinishedGoodsFlag = finishedGoods,
                Color = color,
                SafetyStockLevel = safetyStock,
                ReorderPoint = reorderPoint,
                StandardCost = standardCost,
                ListPrice = listPrice,
                SellStartDate = sellStart,
                SellEndDate = null,
                ModifiedDate = modified
            };
        }

        /// <summary>
        /// 订单头 12 行。<c>onlineorderflag</c>：id 1–8 为真、9–12 为假（<b>8 真 / 4 假</b>）。
        /// 金额取 4 位小数，<c>totaldue = subtotal + taxamt + freight</c>（种子显式写死，便于验证 decimal 不漂）。
        /// </summary>
        private static void SeedOrderHeader(WaahDBLContext db)
        {
            DateTime baseDate = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

            db.InsertInto<SalesOrderHeader>()
                .Values(new SalesOrderHeader[]
                {
                    NewOrder(1, 23153.2339m, 1457.3288m, 225.7600m, 24836.3227m, true, baseDate),
                    NewOrder(2, 32474.9324m, 2028.4333m, 261.6700m, 34765.0357m, true, baseDate.AddDays(1)),
                    NewOrder(3, 472.3108m, 25.0995m, 3.4700m, 500.8803m, true, baseDate.AddDays(2)),
                    NewOrder(4, 36865.8012m, 2304.1126m, 298.5100m, 39468.4238m, true, baseDate.AddDays(3)),
                    NewOrder(5, 1457.3288m, 91.0831m, 9.7600m, 1558.1719m, true, baseDate.AddDays(4)),
                    NewOrder(6, 100.0000m, 8.0000m, 2.0000m, 110.0000m, true, baseDate.AddDays(5)),
                    NewOrder(7, 200.0000m, 16.0000m, 4.0000m, 220.0000m, true, baseDate.AddDays(6)),
                    NewOrder(8, 300.0000m, 24.0000m, 6.0000m, 330.0000m, true, baseDate.AddDays(7)),
                    NewOrder(9, 400.0000m, 32.0000m, 8.0000m, 440.0000m, false, baseDate.AddDays(8)),
                    NewOrder(10, 500.0000m, 40.0000m, 10.0000m, 550.0000m, false, baseDate.AddDays(9)),
                    NewOrder(11, 600.0000m, 48.0000m, 12.0000m, 660.0000m, false, baseDate.AddDays(10)),
                    NewOrder(12, 700.0000m, 56.0000m, 14.0000m, 770.0000m, false, baseDate.AddDays(11))
                })
                .Execute();
        }

        private static SalesOrderHeader NewOrder(
            int id, decimal subTotal, decimal taxAmt, decimal freight, decimal totalDue,
            bool online, DateTime orderDate)
        {
            return new SalesOrderHeader
            {
                SalesOrderId = id,
                OrderDate = orderDate,
                DueDate = orderDate.AddDays(12),
                ShipDate = orderDate.AddDays(7),
                OnlineOrderFlag = online,
                SalesOrderNumber = "SO-" + id.ToString("000", System.Globalization.CultureInfo.InvariantCulture),
                CustomerId = ((id - 1) % 6) + 1,
                SubTotal = subTotal,
                TaxAmt = taxAmt,
                Freight = freight,
                TotalDue = totalDue
            };
        }

        /// <summary>
        /// 订单明细 24 行（每单 2 行，<c>salesorderdetailid</c> 1 / 2）。
        /// <c>linetotal = orderqty × unitprice × (1 − unitpricediscount)</c>，种子显式写死。
        /// </summary>
        private static void SeedOrderDetail(WaahDBLContext db)
        {
            db.InsertInto<SalesOrderDetail>()
                .Values(new SalesOrderDetail[]
                {
                    NewLine(1, 1, 1, 316, 8.0000m, 0.0000m),
                    NewLine(1, 2, 2, 317, 10.0000m, 0.0500m),
                    NewLine(2, 1, 3, 318, 12.0000m, 0.0000m),
                    NewLine(2, 2, 1, 319, 14.0000m, 0.1000m),
                    NewLine(3, 1, 2, 320, 16.0000m, 0.0000m),
                    NewLine(3, 2, 4, 321, 18.0000m, 0.2500m),
                    NewLine(4, 1, 1, 322, 20.0000m, 0.0000m),
                    NewLine(4, 2, 5, 323, 22.0000m, 0.1000m),
                    NewLine(5, 1, 2, 316, 24.0000m, 0.0000m),
                    NewLine(5, 2, 3, 317, 26.0000m, 0.0500m),
                    NewLine(6, 1, 6, 318, 28.0000m, 0.0000m),
                    NewLine(6, 2, 1, 319, 30.0000m, 0.2000m),
                    NewLine(7, 1, 2, 320, 32.0000m, 0.0000m),
                    NewLine(7, 2, 4, 321, 34.0000m, 0.1000m),
                    NewLine(8, 1, 1, 322, 36.0000m, 0.0000m),
                    NewLine(8, 2, 3, 323, 38.0000m, 0.0500m),
                    NewLine(9, 1, 2, 316, 40.0000m, 0.0000m),
                    NewLine(9, 2, 5, 317, 42.0000m, 0.1000m),
                    NewLine(10, 1, 1, 318, 44.0000m, 0.0000m),
                    NewLine(10, 2, 2, 319, 46.0000m, 0.2500m),
                    NewLine(11, 1, 3, 320, 48.0000m, 0.0000m),
                    NewLine(11, 2, 1, 321, 50.0000m, 0.0500m),
                    NewLine(12, 1, 2, 322, 52.0000m, 0.0000m),
                    NewLine(12, 2, 4, 323, 54.0000m, 0.1000m)
                })
                .Execute();
        }

        private static SalesOrderDetail NewLine(
            int orderId, int detailId, short qty, int productId, decimal unitPrice, decimal discount)
        {
            decimal lineTotal = qty * unitPrice * (1m - discount);

            return new SalesOrderDetail
            {
                SalesOrderId = orderId,
                SalesOrderDetailId = detailId,
                OrderQty = qty,
                ProductId = productId,
                UnitPrice = unitPrice,
                UnitPriceDiscount = discount,
                LineTotal = lineTotal
            };
        }

        // ─────────────────────────── 列定义（按引擎给类型）───────────────────────────

        private static string PersonColumns(DbEngine engine)
        {
            return Columns(engine,
                "businessentityid", "int", "int", "NUMBER(10)", "INTEGER", "int", isPrimary: true)
                + Columns(engine, "persontype", "nvarchar(2)", "varchar(2)", "VARCHAR2(2)", "TEXT", "varchar(2)")
                + Columns(engine, "namestyle", "bit", "tinyint(1)", "NUMBER(1)", "INTEGER", "boolean")
                + Columns(engine, "title", "nvarchar(8)", "varchar(8)", "VARCHAR2(8)", "TEXT", "varchar(8)", nullable: true)
                + Columns(engine, "firstname", "nvarchar(50)", "varchar(50)", "VARCHAR2(50)", "TEXT", "varchar(50)")
                + Columns(engine, "middlename", "nvarchar(50)", "varchar(50)", "VARCHAR2(50)", "TEXT", "varchar(50)", nullable: true)
                + Columns(engine, "lastname", "nvarchar(50)", "varchar(50)", "VARCHAR2(50)", "TEXT", "varchar(50)")
                + Columns(engine, "suffix", "nvarchar(10)", "varchar(10)", "VARCHAR2(10)", "TEXT", "varchar(10)", nullable: true)
                + Columns(engine, "emailpromotion", "int", "int", "NUMBER(10)", "INTEGER", "int")
                + Columns(engine, "modifieddate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp");
        }

        private static string OrderHeaderColumns(DbEngine engine)
        {
            return Columns(engine, "salesorderid", "int", "int", "NUMBER(10)", "INTEGER", "int", isPrimary: true)
                + Columns(engine, "orderdate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp")
                + Columns(engine, "duedate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp")
                + Columns(engine, "shipdate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp", nullable: true)
                + Columns(engine, "onlineorderflag", "bit", "tinyint(1)", "NUMBER(1)", "INTEGER", "boolean")
                + Columns(engine, "salesordernumber", "nvarchar(25)", "varchar(25)", "VARCHAR2(25)", "TEXT", "varchar(25)")
                + Columns(engine, "customerid", "int", "int", "NUMBER(10)", "INTEGER", "int")
                + Columns(engine, "subtotal", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "taxamt", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "freight", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "totaldue", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)");
        }

        private static string OrderDetailColumns(DbEngine engine)
        {
            // 复合主键：两列都标 PRIMARY KEY（表级约束在 Ddl 里由 canBeNull=false 的列拼成）。
            return Columns(engine, "salesorderid", "int", "int", "NUMBER(10)", "INTEGER", "int")
                + Columns(engine, "salesorderdetailid", "int", "int", "NUMBER(10)", "INTEGER", "int")
                + Columns(engine, "orderqty", "smallint", "smallint", "NUMBER(5)", "INTEGER", "smallint")
                + Columns(engine, "productid", "int", "int", "NUMBER(10)", "INTEGER", "int")
                + Columns(engine, "unitprice", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "unitpricediscount", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "linetotal", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)");
        }

        private static string ProductColumns(DbEngine engine)
        {
            return Columns(engine, "productid", "int", "int", "NUMBER(10)", "INTEGER", "int", isPrimary: true)
                + Columns(engine, "name", "nvarchar(50)", "varchar(50)", "VARCHAR2(50)", "TEXT", "varchar(50)")
                + Columns(engine, "productnumber", "nvarchar(25)", "varchar(25)", "VARCHAR2(25)", "TEXT", "varchar(25)")
                + Columns(engine, "makeflag", "bit", "tinyint(1)", "NUMBER(1)", "INTEGER", "boolean")
                + Columns(engine, "finishedgoodsflag", "bit", "tinyint(1)", "NUMBER(1)", "INTEGER", "boolean")
                + Columns(engine, "color", "nvarchar(15)", "varchar(15)", "VARCHAR2(15)", "TEXT", "varchar(15)", nullable: true)
                + Columns(engine, "safetystocklevel", "smallint", "smallint", "NUMBER(5)", "INTEGER", "smallint")
                + Columns(engine, "reorderpoint", "smallint", "smallint", "NUMBER(5)", "INTEGER", "smallint")
                + Columns(engine, "standardcost", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "listprice", "decimal(18,4)", "decimal(18,4)", "NUMBER(18,4)", "REAL", "numeric(18,4)")
                + Columns(engine, "sellstartdate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp")
                + Columns(engine, "sellenddate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp", nullable: true)
                + Columns(engine, "modifieddate", "datetime", "datetime", "TIMESTAMP", "TEXT", "timestamp");
        }

        private static string Columns(
            DbEngine engine, string name, string sqlServer, string mySql, string oracle, string sqlite, string postgreSql,
            bool nullable = false, bool isPrimary = false)
        {
            string type;
            switch (engine)
            {
                case DbEngine.SqlServer:
                    type = sqlServer;
                    break;
                case DbEngine.MySql:
                    type = mySql;
                    break;
                case DbEngine.Oracle:
                    type = oracle;
                    break;
                case DbEngine.Sqlite:
                    type = sqlite;
                    break;
                default:
                    type = postgreSql;
                    break;
            }

            string quoted = RealDbTargets.Quote(engine, name);
            string body = quoted + " " + type + (nullable ? " NULL" : " NOT NULL");

            // 单列主键：直接跟在列定义后（复合主键在 Ddl 里拼表级约束）。
            if (isPrimary)
            {
                body += " PRIMARY KEY";
            }

            return body + ", ";
        }

        /// <summary>拼一条完整 DDL。列定义串自带尾逗号，这里削掉再补右括号。</summary>
        private static string Ddl(DbEngine engine, string table, string columns)
        {
            string body = columns.TrimEnd(' ', ',');

            // 复合主键：订单明细的两列联合主键（其余表是单列主键，已在列定义里声明）。
            if (table == OrderDetailTable)
            {
                body += ", PRIMARY KEY (" + RealDbTargets.Quote(engine, "salesorderid")
                    + ", " + RealDbTargets.Quote(engine, "salesorderdetailid") + ")";
            }

            string rel = RealDbTargets.Rel(engine, RealDbTargets.TestSchema, table);

            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "IF NOT EXISTS (SELECT * FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.name = '" + table + "' AND s.name = '" + RealDbTargets.TestSchema + "') "
                        + "CREATE TABLE " + rel + " (" + body + ")";

                case DbEngine.MySql:
                    return "CREATE TABLE IF NOT EXISTS " + rel + " (" + body + ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Sqlite:
                    return "CREATE TABLE IF NOT EXISTS " + rel + " (" + body + ")";

                case DbEngine.Oracle:
                    // Oracle 无 IF NOT EXISTS：用 PL/SQL 吞掉 ORA-00955（对象名已用）。
                    return "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE " + rel.Replace("'", "''") + " (" + body + ")';"
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;";

                default:
                    return "CREATE TABLE IF NOT EXISTS " + rel + " (" + body + ")";
            }
        }
    }
}
