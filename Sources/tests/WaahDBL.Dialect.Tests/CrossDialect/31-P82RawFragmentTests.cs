using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// P82：<c>Sql.Raw&lt;T&gt;</c> 单泛型入口 + <c>Sql.Param</c> 载体的跨方言验收（正样）。
    /// <para>
    /// P80 的三通道（<c>Cond</c> / <c>Number&lt;T&gt;</c> / <c>Value&lt;T&gt;</c>）已退役：
    /// 谓词位写 <c>Sql.Raw&lt;bool&gt;(…)</c>，值位写 <c>Sql.Raw&lt;T&gt;(…)</c>，T 即值类型。
    /// </para>
    /// <para>
    /// 与 P69（<c>Sql.Raw&lt;T&gt;(sql, params object[])</c> + <c>@rawN</c> 下标）的区别有两点，
    /// 这两点正是本组用例要钉死的：
    /// <list type="bullet">
    /// <item><b>占位符按名字，不按下标</b>：片段里写 <c>@qty</c>，名字由 <c>Sql.Param("qty", …)</c> 给出。
    /// 一个名字可以在片段里出现<b>多次</b>（一个值用多处），参数清单里仍只有一条。</item>
    /// <item><b>前缀转写与 P69 同款</b>：四家前缀是 <c>@</c>、Oracle 是 <c>:</c>，
    /// 由 <c>RawFragmentWriter</c> 把「已登记的 <c>@名字</c>」换成本方言前缀。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么 Join 条件那组是 5 个 [Fact] 而不是一个 [Theory]</b>：片段是<b>方言专有文本</b>，
    /// 引用外层列必须自带该方言的引号（<c>[o].[Id]</c> / <c>"o"."Id"</c> / <c>`o`.`Id`</c>）。
    /// 同一段片段不可能同时喂给五家——这一点本身就是设计约束，不是测试的偷懒。
    /// </para>
    /// <para>
    /// <b>⑩ 组（Concat）是 P82-p-a 的配套</b>：XML 坏例点名「<c>"@a + @b"</c> 不是通用字符串拼接」，
    /// 并把出路写成 <c>Sql.Func.Concat</c>。按 P67b 教训（<b>写进文档的「出路」必须自己先走一遍</b>），
    /// 这里把那条出路补成正例：<c>Len( Concat( Raw, Raw ) )</c> 三层嵌套 + 一条只断言
    /// 参数元数据的用例（SQL 文本相同、<c>DbType</c> 不同 ⇒ 金样看不见）。
    /// </para>
    /// <para>
    /// <b>⑪ 组（CASE × Func × Raw 的组合边界）是 P82-q/P82-r 拍板的落地</b>：用户把三条边界定死为
    /// ① <c>Sql.Raw&lt;T&gt;</c> 内部<b>不能</b>嵌 <c>Sql.Func.*</c> / <c>Sql.Case</c> / <c>Sql.CaseWhen</c>；
    /// ② 反过来<b>允许</b>（函数 / CASE 的槽位里放 Raw）；
    /// ③ <c>Sql.Func.*</c> 与 <c>Sql.Case</c> / <c>Sql.CaseWhen</c> 可<b>任意组合</b>。
    /// 边界③原先只在 <c>.probe/p82nest</c> 探针里跑过（F 组 14/14），本组把其中「深度」三格
    /// （三层 / CASE 嵌 CASE / 四层）补成正式测试；同时补 X2 ——
    /// <c>Sql.Raw&lt;bool&gt;</c> 落<b>简单式操作数位</b>是 Raw 做操作数的<b>唯一合法形态</b>
    /// （同位放条件表达式片段则产出非法 SQL，且与 X2 的 AST <b>逐行同构</b>、构建期不可分 ⇒
    /// 拍板<b>不补</b>守卫，见 <c>.probe/p82nest/P82-三条边界实测.md</c> §4）。
    /// </para>
    /// </summary>
    public class P82RawFragmentTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static string Render(string dialectName, Func<WaahDBLContext, string> build)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return build(db);
            }
        }

        // ═══════════ ① 谓词位（Where）：片段无参 ═══════════
        // 单表无别名链 → FROM 不带别名，片段里的列也用无限定名（与生成的其余列一致）。

        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (dbo.Fn_Score(lot_no) > 5)")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > 5)")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE (dbo.Fn_Score(lot_no) > 5)")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > 5)")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > 5)")]
        public void 谓词位_Cond_片段无参_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Where(x => Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5"))
                .Select(x => x)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ ② 谓词位 + 有参：@n 与 @p0 两个命名空间并存 ═══════════

        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE [Id] > @p0 AND (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"Id\" > @p0 AND (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE `Id` > @p0 AND (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"Id\" > :p0 AND (dbo.Fn_Score(lot_no) > :n)")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE \"Id\" > @p0 AND (dbo.Fn_Score(lot_no) > @n)")]
        public void 谓词位_有参_两个参数命名空间并存_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Where(x => x.Id > 1 && Sql.Raw<bool>("dbo.Fn_Score(lot_no) > @n", Sql.Param("n", 5m)))
                .Select(x => x)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 参数<b>值</b>也要钉住：光看 SQL 文本，「@p0 与 @n 各自绑到了什么」是看不出来的。
        /// 这条同时否认了两种错法：载体名没被用上（退化成旧的下标编号）、两个参数的值被写反。
        /// </summary>
        [Fact]
        public void 谓词位_有参_两个命名空间的参数值与顺序()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<TinyProbe>()
                    .Where(x => x.Id > 1 && Sql.Raw<bool>("dbo.Fn_Score(lot_no) > @n", Sql.Param("n", 5m)))
                    .Select(x => x)
                    .ToRendered();

                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal("@p0", rendered.Parameters[0].Name);
                Assert.Equal(1, rendered.Parameters[0].Value);
                Assert.Equal("@n", rendered.Parameters[1].Name);
                Assert.Equal(5m, rendered.Parameters[1].Value);
            }
        }

        // ═══════════ ③ 片段内重复引用同一个名字：一个载体、多处使用 ═══════════

        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[status] AS [o_Status] FROM [dbo].[t_order] AS [o]"
            + " WHERE (o.qty > @qty AND o.status = @st AND o.other > @qty)")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE (o.qty > @qty AND o.status = @st AND o.other > @qty)")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`status` AS `o_Status` FROM `dbo`.`t_order` AS `o`"
            + " WHERE (o.qty > @qty AND o.status = @st AND o.other > @qty)")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" \"o\""
            + " WHERE (o.qty > :qty AND o.status = :st AND o.other > :qty)")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE (o.qty > @qty AND o.status = @st AND o.other > @qty)")]
        public void 谓词位_同一名字在片段里重复引用_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<DmlOrderProbe>("o")
                .Where(o => Sql.Raw<bool>(
                    "o.qty > @qty AND o.status = @st AND o.other > @qty",
                    Sql.Param("qty", 5m),
                    Sql.Param("st", "OPEN")))
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 「一个名字用多处」时参数清单必须<b>只有一条</b>——重复引用不是重复登记。
        /// </summary>
        [Fact]
        public void 片段内重复引用_参数清单只有一条()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<DmlOrderProbe>("o")
                    .Where(o => Sql.Raw<bool>("o.qty > @qty OR o.ref > @qty", Sql.Param("qty", 5m)))
                    .Select(o => o)
                    .ToRendered();

                Assert.Equal("(o.qty > @qty OR o.ref > @qty)", ExtractWhere(rendered.Sql));
                Assert.Single(rendered.Parameters);
                Assert.Equal("@qty", rendered.Parameters[0].Name);
            }
        }

        // ═══════════ ④ 值位（Select 投影）：Number<T> 与 Value<T> ═══════════

        [Theory]
        [InlineData("SqlServer",
            "SELECT (dbo.Fn_Score(lot_no)) AS [S] FROM [dbo].[tiny]")]
        [InlineData("PostgreSql",
            "SELECT (dbo.Fn_Score(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        [InlineData("MySql",
            "SELECT (dbo.Fn_Score(lot_no)) AS `S` FROM `dbo`.`tiny`")]
        [InlineData("Oracle",
            "SELECT (dbo.Fn_Score(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        [InlineData("Sqlite",
            "SELECT (dbo.Fn_Score(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        public void 值位_Number泛型投影_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Select(x => new { S = Sql.Raw<decimal>("dbo.Fn_Score(lot_no)") })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// <c>Value&lt;string&gt;</c>：<c>string</c> 是引用类型，进不了 <c>Number&lt;T&gt;</c>
        /// （<c>T : INumber&lt;T&gt;</c> 会在编译期报 <c>CS0311</c>），必须由 <c>Value&lt;T&gt;</c> 承载。
        /// 这也是 <c>Value&lt;T&gt;</c> <b>不能</b>写成 <c>where T : struct</c> 的原因 ——
        /// 那样连最常见的字符串投影都会被一并挡掉。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT (dbo.Fn_Label(lot_no)) AS [S] FROM [dbo].[tiny]")]
        [InlineData("PostgreSql",
            "SELECT (dbo.Fn_Label(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        [InlineData("MySql",
            "SELECT (dbo.Fn_Label(lot_no)) AS `S` FROM `dbo`.`tiny`")]
        [InlineData("Oracle",
            "SELECT (dbo.Fn_Label(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        [InlineData("Sqlite",
            "SELECT (dbo.Fn_Label(lot_no)) AS \"S\" FROM \"dbo\".\"tiny\"")]
        public void 值位_Value字符串投影_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Select(x => new { S = Sql.Raw<string>("dbo.Fn_Label(lot_no)") })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ ⑤ 排序位（OrderBy 的 object 槽）═══════════

        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY (dbo.Fn_Rank(lot_no)) DESC")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY (dbo.Fn_Rank(lot_no)) DESC")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY (dbo.Fn_Rank(lot_no)) DESC")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY (dbo.Fn_Rank(lot_no)) DESC")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" ORDER BY (dbo.Fn_Rank(lot_no)) DESC")]
        public void 排序位_Number带Desc标记_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Select(x => x)
                .OrderBy<TinyProbe>(x => new object[] { Sql.Raw<int>("dbo.Fn_Rank(lot_no)").Desc() })
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ ⑥ Join 的 ON 条件位：片段必须自带本方言的引号 ═══════════

        [Fact]
        public void Join条件位_SqlServer()
        {
            string sql = Render("SqlServer", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => Sql.Raw<bool>("[o].[Id] = [d].[order_id]"))
                .Select((o, d) => new { o.Id, d.Qty })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o]"
                + " INNER JOIN [dbo].[t_detail] AS [d] ON ([o].[Id] = [d].[order_id])",
                sql);
        }

        [Fact]
        public void Join条件位_PostgreSql()
        {
            string sql = Render("PostgreSql", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => Sql.Raw<bool>("\"o\".\"Id\" = \"d\".\"order_id\""))
                .Select((o, d) => new { o.Id, d.Qty })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
                + " INNER JOIN \"dbo\".\"t_detail\" AS \"d\" ON (\"o\".\"Id\" = \"d\".\"order_id\")",
                sql);
        }

        [Fact]
        public void Join条件位_MySql()
        {
            string sql = Render("MySql", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => Sql.Raw<bool>("`o`.`Id` = `d`.`order_id`"))
                .Select((o, d) => new { o.Id, d.Qty })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT `o`.`Id`, `d`.`qty` AS `Qty` FROM `dbo`.`t_order` AS `o`"
                + " INNER JOIN `dbo`.`t_detail` AS `d` ON (`o`.`Id` = `d`.`order_id`)",
                sql);
        }

        [Fact]
        public void Join条件位_Oracle()
        {
            string sql = Render("Oracle", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => Sql.Raw<bool>("\"o\".\"Id\" = \"d\".\"order_id\""))
                .Select((o, d) => new { o.Id, d.Qty })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" \"o\""
                + " INNER JOIN \"dbo\".\"t_detail\" \"d\" ON (\"o\".\"Id\" = \"d\".\"order_id\")",
                sql);
        }

        [Fact]
        public void Join条件位_Sqlite()
        {
            string sql = Render("Sqlite", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => Sql.Raw<bool>("\"o\".\"Id\" = \"d\".\"order_id\""))
                .Select((o, d) => new { o.Id, d.Qty })
                .ToRendered().Sql);

            Assert.Equal(
                "SELECT \"o\".\"Id\", \"d\".\"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\" AS \"o\""
                + " INNER JOIN \"dbo\".\"t_detail\" AS \"d\" ON (\"o\".\"Id\" = \"d\".\"order_id\")",
                sql);
        }

        // ═══════════ ⑦ 赋值位（Set）：必须走表达式重载 ═══════════
        // 常量重载会把 Sql.Raw 当「值」求值（运行期抛标记异常），故值位一律用 o => Sql.Raw<T>(…)。

        [Fact]
        public void 赋值位_Set表达式重载_SqlServer()
        {
            string sql = Render("SqlServer", db => db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                .Update<DmlOrderProbe>()
                .Set(o => o.Status, o => Sql.Raw<string>("dbo.Fn_Score(o.id)"))
                .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                .ToRendered().Sql);

            Assert.Equal(
                "UPDATE [o] SET [o].[status] = (dbo.Fn_Score(o.id))"
                + " FROM [dbo].[t_order] AS [o], [dbo].[t_detail] AS [d]"
                + " WHERE [o].[Id] = [d].[order_id]",
                sql);
        }

        // ═══════════ ⑧ Sql.Param 的显式类型声明（补白名单盲区）═══════════

        /// <summary>
        /// <c>DateTimeOffset</c> 推不出 <c>DbType</c>（不在 TypeRegistry 白名单里），
        /// 显式声明后参数必须带上它 —— 否则 ADO.NET 只能按值类型兜底猜。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[status] AS [o_Status] FROM [dbo].[t_order] AS [o] WHERE (o.created_at > @d)")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\" WHERE (o.created_at > @d)")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`status` AS `o_Status` FROM `dbo`.`t_order` AS `o` WHERE (o.created_at > @d)")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" \"o\" WHERE (o.created_at > :d)")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\" WHERE (o.created_at > @d)")]
        public void 谓词位_显式声明DbType_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<DmlOrderProbe>("o")
                .Where(o => Sql.Raw<bool>(
                    "o.created_at > @d",
                    Sql.Param("d", new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero),
                        System.Data.DbType.DateTimeOffset, null, null, null)))
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>显式声明必须真的落到参数上（光看 SQL 文本看不出来）。</summary>
        [Fact]
        public void 谓词位_显式声明DbType_参数上带DbType()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<DmlOrderProbe>("o")
                    .Where(o => Sql.Raw<bool>(
                        "o.created_at > @d",
                        Sql.Param("d", new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero),
                            System.Data.DbType.DateTimeOffset, null, null, null)))
                    .Select(o => o)
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal("@d", rendered.Parameters[0].Name);
                Assert.Equal(System.Data.DbType.DateTimeOffset, rendered.Parameters[0].DbType);
            }
        }

        // ═══════════ ⑨ 载体名剥前缀 ═══════════

        /// <summary>
        /// 载体名写成 <c>@n</c> / <c>:n</c> 时按逻辑名 <c>n</c> 存（沿用 ProcBuilder 的既有惯例），
        /// 物理前缀一律由方言决定 —— 否则 Oracle 会渲染出 <c>::n</c>。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE (dbo.Fn_Score(lot_no) > @n)")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > :n)")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE (dbo.Fn_Score(lot_no) > @n)")]
        public void 载体名带前缀_剥掉后按方言渲染_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Where(x => Sql.Raw<bool>("dbo.Fn_Score(lot_no) > @n", Sql.Param("@n", 5m)))
                .Select(x => x)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ ⑩ Raw 进 Sql 函数（正例）：跨方言拼接用 Concat ═══════════
        // 坏例见 Sql.Raw<T> 的 XML 注释：手写 "@a + @b" 只在 SQL Server 上是字符串拼接
        //（SQLite / MySQL 静默按数值加法算、PG 报 operator does not exist、Oracle 报 ORA-01722）。
        // 正确出路是库**已收录**的 Sql.Func.Concat —— 这里把这条出路自己走一遍
        //（P67b 教训：写进文档的「出路」必须自己先走一遍，否则可能是假出路）。

        /// <summary>
        /// <c>Sql.Func.Concat(string, string)</c> 是 <b>arity 2</b>，五家各译：
        /// SQL Server / PG / MySQL / Oracle 走 <c>CONCAT(a, b)</c>，<b>只有 SQLite 走 <c>a || b</c></b>。
        /// <para>
        /// 本格同时钉三层嵌套：<c>Len( Concat( Raw, Raw ) )</c> —— Raw 片段作为函数实参、
        /// 函数结果再作为函数实参。片段仍按「方言专有文本」原样落地，只是外层函数名由方言翻译。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (LEN(CONCAT((@a), (@b)) + '|') - 1) > @p0")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH(CONCAT((@a), (@b))) > @p0")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE CHAR_LENGTH(CONCAT_WS('', (@a), (@b))) > @p0")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH(CONCAT((:a), (:b))) > :p0")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH((IFNULL((@a), '') || IFNULL((@b), ''))) > @p0")]
        public void Concat正例_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Where(x => Sql.Func.Length(Sql.Func.Concat(
                    Sql.Raw<string>("@a", Sql.Param("a", "x")),
                    Sql.Raw<string>("@b", Sql.Param("b", "y")))) > 5)
                .Select(x => x)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 三件事一次钉死，都是 SQL 文本<b>看不出来</b>的：
        /// <list type="number">
        /// <item><b>载体名</b>：<c>@a</c> / <c>@b</c> 而不是退化成 <c>@p0</c> / <c>@p1</c>；</item>
        /// <item><b>值没被写反</b>：<c>x</c> 归 <c>@a</c>、<c>y</c> 归 <c>@b</c>；</item>
        /// <item><b>★ 参数声明类型</b>：<c>Sql.Param("a", "x")</c> 建出 <c>DbType=null</c>，
        /// 但翻译期经 <c>TypeRegistry.TryResolve</c> 按值类型推断 ⇒ 落地是 <c>String</c>。
        /// 这一格是本文件里<b>唯一</b>能证明「参数元数据如实传给 ADO.NET」的断言 ——
        /// 只比 SQL 文本时，<c>DbType=Int32</c> 与 <c>DbType=String</c> 渲染出的语句<b>逐字相同</b>。</item>
        /// </list>
        /// </summary>
        [Fact]
        public void Concat正例_三件看不出来的事_载体名与值与参数类型()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<TinyProbe>()
                    .Where(x => Sql.Func.Length(Sql.Func.Concat(
                        Sql.Raw<string>("@a", Sql.Param("a", "x")),
                        Sql.Raw<string>("@b", Sql.Param("b", "y")))) > 5)
                    .Select(x => x)
                    .ToRendered();

                Assert.Equal(3, rendered.Parameters.Count);
                Assert.Equal("@a", rendered.Parameters[0].Name);
                Assert.Equal("x", rendered.Parameters[0].Value);
                Assert.Equal(System.Data.DbType.String, rendered.Parameters[0].DbType);
                Assert.Equal("@b", rendered.Parameters[1].Name);
                Assert.Equal("y", rendered.Parameters[1].Value);
                Assert.Equal(System.Data.DbType.String, rendered.Parameters[1].DbType);
                Assert.Equal("@p0", rendered.Parameters[2].Name);
                Assert.Equal(5, rendered.Parameters[2].Value);
            }
        }

        /// <summary>
        /// <c>Concat</c> 只有 <b>arity 2</b>，多段拼接必须<b>嵌套</b>——这不是取舍，是
        /// <b>Oracle 的硬约束</b>（<c>CONCAT</c> 只收 2 个实参，没有 variadic 形态）。
        /// 本格把「嵌套」这条文档里点名的写法钉住：三层 Raw 全部落进两个嵌套的 Concat。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (LEN(CONCAT(CONCAT((@a), (@b)), (@c)) + '|') - 1) > @p0")]
        [InlineData("PostgreSql",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH(CONCAT(CONCAT((@a), (@b)), (@c))) > @p0")]
        [InlineData("MySql",
            "SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE CHAR_LENGTH(CONCAT_WS('', CONCAT_WS('', (@a), (@b)), (@c))) > @p0")]
        [InlineData("Oracle",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH(CONCAT(CONCAT((:a), (:b)), (:c))) > :p0")]
        [InlineData("Sqlite",
            "SELECT \"Id\", \"lot_no\" AS \"LotNo\" FROM \"dbo\".\"tiny\" WHERE LENGTH((IFNULL((IFNULL((@a), '') || IFNULL((@b), '')), '') || IFNULL((@c), ''))) > @p0")]
        public void Concat嵌套_超过两个实参必须层层嵌套_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<TinyProbe>()
                .Where(x => Sql.Func.Length(Sql.Func.Concat(Sql.Func.Concat(
                    Sql.Raw<string>("@a", Sql.Param("a", "x")),
                    Sql.Raw<string>("@b", Sql.Param("b", "y"))),
                    Sql.Raw<string>("@c", Sql.Param("c", "z")))) > 5)
                .Select(x => x)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        // ═══════════ ⑪ CASE × Func × Raw 的组合边界（P82-q / P82-r 落地）═══════════
        // 三条边界（用户 2026-10-09 定）：
        //   ① Raw 内不能嵌 Sql.Func / Case / CaseWhen；
        //   ② Sql.Func / Case / CaseWhen 内允许 Raw；
        //   ③ Sql.Func 与 Case / CaseWhen 可任意组合（深度不受限）。
        // 组合之所以成立：三者在 AST 层同族（都是 SqlNodeBase 子类），渲染器递归处理子节点 ⇒
        // 无需任何新代码路径。金样由 .probe/p82gold（真渲染器）产出后逐字抄录。

        /// <summary>
        /// X2：<c>Sql.Raw&lt;bool&gt;</c> 落在<b>简单式 CASE 的操作数位</b> —— Raw 做操作数的<b>唯一合法形态</b>。
        /// <para>
        /// 与它 <b>AST 逐行同构</b>的 X3（同位换成条件表达式片段 <c>"o.qty > 1"</c>）渲染出的 SQL
        /// 在 SQL Server 上非法，但两者在树里都是「<c>Raw&lt;bool&gt;</c> 落在操作数位」
        /// （<c>RawNode</c> 只有「片段文本 + 载体」，读不到语义）⇒ 任何「Raw 落操作数位即拦」
        /// 的判据都会连 X2 一起否掉，故拍板<b>不补</b>守卫。本格的作用正是把这个合法形态钉住：
        /// 将来若有人补上那条判据，这里必红。
        /// </para>
        /// <para>
        /// 片段 <c>"o.IsActive"</c> 指向 <see cref="GuardProbe"/> 的布尔列 —— 但那是<b>调用方</b>的约定：
        /// Raw 片段是方言专有文本，库<b>不</b>解析它。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[IsActive] AS [o_IsActive], [o].[Name] AS [o_Name],"
            + " [o].[OptionalSeq] AS [o_OptionalSeq] FROM [GuardProbe] AS [o]"
            + " WHERE CASE (o.IsActive) WHEN @p0 THEN @p1 ELSE @p2 END = @p3")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"IsActive\" AS \"o_IsActive\", \"o\".\"Name\" AS \"o_Name\","
            + " \"o\".\"OptionalSeq\" AS \"o_OptionalSeq\" FROM \"GuardProbe\" AS \"o\""
            + " WHERE CASE (o.IsActive) WHEN @p0 THEN @p1 ELSE @p2 END = @p3")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`IsActive` AS `o_IsActive`, `o`.`Name` AS `o_Name`,"
            + " `o`.`OptionalSeq` AS `o_OptionalSeq` FROM `GuardProbe` AS `o`"
            + " WHERE CASE (o.IsActive) WHEN @p0 THEN @p1 ELSE @p2 END = @p3")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"IsActive\" AS \"o_IsActive\", \"o\".\"Name\" AS \"o_Name\","
            + " \"o\".\"OptionalSeq\" AS \"o_OptionalSeq\" FROM \"GuardProbe\" \"o\""
            + " WHERE CASE (o.IsActive) WHEN :p0 THEN :p1 ELSE :p2 END = :p3")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"IsActive\" AS \"o_IsActive\", \"o\".\"Name\" AS \"o_Name\","
            + " \"o\".\"OptionalSeq\" AS \"o_OptionalSeq\" FROM \"GuardProbe\" AS \"o\""
            + " WHERE CASE (o.IsActive) WHEN @p0 THEN @p1 ELSE @p2 END = @p3")]
        public void 简单式操作数位放Raw_片段是布尔列_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<GuardProbe>("o")
                .Where(o => Sql.Case(Sql.Raw<bool>("o.IsActive")).When(true, "t").Else("f").End() == "t")
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 组合<b>三层</b>：<c>Func.Length( Func.Concat( CASE( Func.Upper ) ) )</c> ——
        /// 外层函数、中层函数、内层 CASE，且 CASE 的<b>结果位</b>又放了一个函数。
        /// <para>
        /// 钉两件事：①深度不受限（渲染器递归子节点）；② <b>SQLite 的 <c>Concat</c> 走 <c>||</c></b>
        /// 且括号位置正确（<c>(CASE … END || @p2)</c>），其余四家走 <c>CONCAT</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[status] AS [o_Status] FROM [dbo].[t_order] AS [o]"
            + " WHERE (LEN(CONCAT(CASE WHEN [o].[Id] > @p0 THEN UPPER([o].[status]) ELSE @p1 END, @p2) + '|') - 1) > @p3")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE LENGTH(CONCAT(CASE WHEN \"o\".\"Id\" > @p0 THEN UPPER(\"o\".\"status\") ELSE @p1 END, @p2)) > @p3")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`status` AS `o_Status` FROM `dbo`.`t_order` AS `o`"
            + " WHERE CHAR_LENGTH(CONCAT_WS('', CASE WHEN `o`.`Id` > @p0 THEN UPPER(`o`.`status`) ELSE @p1 END, @p2)) > @p3")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" \"o\""
            + " WHERE LENGTH(CONCAT(CASE WHEN \"o\".\"Id\" > :p0 THEN UPPER(\"o\".\"status\") ELSE :p1 END, :p2)) > :p3")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE LENGTH((IFNULL(CASE WHEN \"o\".\"Id\" > @p0 THEN UPPER(\"o\".\"status\") ELSE @p1 END, '') || IFNULL(@p2, ''))) > @p3")]
        public void 组合_函数包CASE再进Concat_三层_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<DmlOrderProbe>("o")
                .Where(o => Sql.Func.Length(Sql.Func.Concat(
                        Sql.CaseWhen(o.Id > 1, Sql.Func.Upper(o.Status)).Else("b").End(),
                        "C")) > 0)
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 组合：<b>CASE 嵌 CASE</b> —— 外层搜索式 CASE 的<b>结果位</b>放了一个完整的搜索式 CASE。
        /// 两形态同族（都是 <c>CaseNode</c> 的构造结果），渲染器递归 ⇒ 嵌套深度不受限。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[status] AS [o_Status] FROM [dbo].[t_order] AS [o]"
            + " WHERE CASE WHEN [o].[Id] > @p0 THEN CASE WHEN [o].[status] = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END = @p5")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE CASE WHEN \"o\".\"Id\" > @p0 THEN CASE WHEN \"o\".\"status\" = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END = @p5")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`status` AS `o_Status` FROM `dbo`.`t_order` AS `o`"
            + " WHERE CASE WHEN `o`.`Id` > @p0 THEN CASE WHEN `o`.`status` = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END = @p5")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" \"o\""
            + " WHERE CASE WHEN \"o\".\"Id\" > :p0 THEN CASE WHEN \"o\".\"status\" = :p1 THEN :p2 ELSE :p3 END"
            + " ELSE :p4 END = :p5")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE CASE WHEN \"o\".\"Id\" > @p0 THEN CASE WHEN \"o\".\"status\" = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END = @p5")]
        public void 组合_CASE嵌CASE_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<DmlOrderProbe>("o")
                .Where(o => Sql.CaseWhen(o.Id > 1,
                        Sql.CaseWhen(o.Status == "a", "a").Else("b").End())
                    .Else("c").End() == "c")
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 组合<b>四层</b>：<c>Func.Length( CASE( CASE ) )</c> —— 函数 → CASE → CASE → 常量。
        /// 与上格的差别只在「最外层再包一个函数」，用来证明「函数包 CASE」与「CASE 嵌 CASE」
        /// 这两条边界<b>可以叠加</b>，不是各自孤立成立。
        /// </summary>
        [Theory]
        [InlineData("SqlServer",
            "SELECT [o].[Id] AS [o_Id], [o].[status] AS [o_Status] FROM [dbo].[t_order] AS [o]"
            + " WHERE (LEN(CASE WHEN [o].[Id] > @p0 THEN CASE WHEN [o].[status] = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END + '|') - 1) > @p5")]
        [InlineData("PostgreSql",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE LENGTH(CASE WHEN \"o\".\"Id\" > @p0 THEN CASE WHEN \"o\".\"status\" = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END) > @p5")]
        [InlineData("MySql",
            "SELECT `o`.`Id` AS `o_Id`, `o`.`status` AS `o_Status` FROM `dbo`.`t_order` AS `o`"
            + " WHERE CHAR_LENGTH(CASE WHEN `o`.`Id` > @p0 THEN CASE WHEN `o`.`status` = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END) > @p5")]
        [InlineData("Oracle",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" \"o\""
            + " WHERE LENGTH(CASE WHEN \"o\".\"Id\" > :p0 THEN CASE WHEN \"o\".\"status\" = :p1 THEN :p2 ELSE :p3 END"
            + " ELSE :p4 END) > :p5")]
        [InlineData("Sqlite",
            "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"status\" AS \"o_Status\" FROM \"dbo\".\"t_order\" AS \"o\""
            + " WHERE LENGTH(CASE WHEN \"o\".\"Id\" > @p0 THEN CASE WHEN \"o\".\"status\" = @p1 THEN @p2 ELSE @p3 END"
            + " ELSE @p4 END) > @p5")]
        public void 组合_函数包两层CASE_四层_五方言对照(string dialectName, string expected)
        {
            string sql = Render(dialectName, db => db.From<DmlOrderProbe>("o")
                .Where(o => Sql.Func.Length(
                        Sql.CaseWhen(o.Id > 1,
                                Sql.CaseWhen(o.Status == "a", "a").Else("b").End())
                            .Else("c").End()) > 0)
                .Select(o => o)
                .ToRendered().Sql);

            Assert.Equal(expected, sql);
        }

        /// <summary>
        /// 「CASE 嵌 CASE」的参数<b>编号与值是按什么顺序登记的</b> —— SQL 文本看不出这件事，
        /// 但顺序错了会把值静默配错（<c>@p1</c> / <c>@p2</c> 都是 <c>"a"</c>，看起来对，其实全靠次序）。
        /// <para>
        /// 期望（真渲染器产出）：<c>@p0=1</c> · <c>@p1="a"</c> · <c>@p2="a"</c> · <c>@p3="b"</c>
        /// · <c>@p4="c"</c> · <c>@p5="c"</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 组合_CASE嵌CASE_参数顺序与值()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                RenderedSql rendered = db.From<DmlOrderProbe>("o")
                    .Where(o => Sql.CaseWhen(o.Id > 1,
                            Sql.CaseWhen(o.Status == "a", "a").Else("b").End())
                        .Else("c").End() == "c")
                    .Select(o => o)
                    .ToRendered();

                Assert.Equal(6, rendered.Parameters.Count);
                Assert.Equal("@p0", rendered.Parameters[0].Name);
                Assert.Equal(1, rendered.Parameters[0].Value);
                Assert.Equal("@p1", rendered.Parameters[1].Name);
                Assert.Equal("a", rendered.Parameters[1].Value);
                Assert.Equal("@p2", rendered.Parameters[2].Name);
                Assert.Equal("a", rendered.Parameters[2].Value);
                Assert.Equal("@p3", rendered.Parameters[3].Name);
                Assert.Equal("b", rendered.Parameters[3].Value);
                Assert.Equal("@p4", rendered.Parameters[4].Name);
                Assert.Equal("c", rendered.Parameters[4].Value);
                Assert.Equal("@p5", rendered.Parameters[5].Name);
                Assert.Equal("c", rendered.Parameters[5].Value);
            }
        }

        /// <summary>取 WHERE 之后的片段（用于只需比对片段本身的断言）。</summary>
        private static string ExtractWhere(string sql)
        {
            int at = sql.IndexOf(" WHERE ", StringComparison.Ordinal);
            return at < 0 ? sql : sql.Substring(at + 7);
        }
    }
}
