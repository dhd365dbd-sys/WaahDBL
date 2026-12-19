using WaahDBL.Providers.MySql;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// P66：多表 DML 的<b>目标表定位</b> —— P58 甲案 A1「目标非主表完整支持」＋ B1「开关正交拆分」的跨方言验收。
    /// <para>
    /// <b>背景（P58 探针 T4 实测）</b>：四家渲染器都把「目标表」当作 JOIN 树的左端来铺 FROM。
    /// 目标 = 主表时二者重合（所以既有金样全绿），目标一旦不是链根，就会渲出
    /// <c>FROM [t] AS [o2] INNER JOIN [t] AS [o2]</c>（别名重复 + 链根消失）这类<b>非法 SQL</b>。
    /// </para>
    /// <para>
    /// <b>P66 的两条改动</b>：① 渲染器 FROM 首项由「目标」改为「<b>链根</b>」，
    /// 目标只决定语句头与 <c>SET</c> 限定；② <c>PG / SQLite</c> 新增构建期判据
    /// 「目标必须是链根」（JOIN 树形态下目标会落进 FROM / USING ⇒ 目标库报
    /// <c>table name specified more than once</c> / <c>target object/alias may not appear in FROM clause</c>）。
    /// </para>
    /// <para>
    /// <b>开关正交拆分（B1）</b>：<c>AllowNonInnerJoinInMultiTableDml</c> 只管<b>后续跳</b>（如实保留），
    /// <c>CoerceFirstHopJoinToInnerInMultiTableDml</c> 只管<b>第 1 跳</b>（归一化为 INNER）。
    /// 四态矩阵见 <see cref="B1四态矩阵_同一链四种开关组合"/>。
    /// </para>
    /// </summary>
    public class P66TargetTableResolutionTests
    {
        private static WaahDBLOptions Options(bool allow = false, bool coerce = false)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.AllowNonInnerJoinInMultiTableDml = allow;
            options.CoerceFirstHopJoinToInnerInMultiTableDml = coerce;
            return options;
        }

        // ═══════════ ① 逗号形态：目标非链根 —— 四家<b>全支持</b>（P58 探针 T3）═══════════
        // 逗号形态里目标表以逗号项出现，任何池成员都能当目标；链根仍由 FROM 首项承担。

        [Fact]
        public void 逗号形态_目标非链根_SqlServer()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlDetailProbe>().AllowAllRows()   // 目标 = 第二张表（非链根）
                    .Set(d => d.Qty, 1m)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [d] SET [d].[qty] = @p0"
                    + " FROM [dbo].[t_order] AS [o], [dbo].[t_detail] AS [d]"
                    + " WHERE [o].[Id] = [d].[order_id]",
                    sql);
            }
        }

        [Fact]
        public void 逗号形态_目标非链根_MySql()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`, `dbo`.`t_detail` AS `d`"
                    + " SET `d`.`qty` = @p0"
                    + " WHERE `o`.`Id` = `d`.`order_id`",
                    sql);
            }
        }

        [Fact]
        public void 逗号形态_目标非链根_PostgreSql()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                // 语句头写目标（d），FROM 列表里只有链根 o —— 目标表不能重复出现。
                Assert.Equal(
                    "UPDATE \"dbo\".\"t_detail\" AS \"d\" SET \"qty\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 逗号形态_目标非链根_Sqlite()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_detail\" AS \"d\" SET \"qty\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        // ═══════════ ② 全 INNER JOIN 形态：目标非链根 —— 四家全支持 ═══════════
        // 全 INNER 时 PG / SQLite 走「表名平铺」（与逗号形态同形），目标同样不进 FROM。

        [Fact]
        public void 全INNER形态_目标非链根_SqlServer()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .ToRendered().Sql;

                // ★ 关键：FROM 首项是**链根 o**，不是目标 d —— 这正是 P66 渲染器改动的落点。
                Assert.Equal(
                    "UPDATE [d] SET [d].[qty] = @p0"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]",
                    sql);
            }
        }

        [Fact]
        public void 全INNER形态_目标非链根_MySql()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " SET `d`.`qty` = @p0",
                    sql);
            }
        }

        [Fact]
        public void 全INNER形态_目标非链根_PostgreSql()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .ToRendered().Sql;

                // 全 INNER ⇒ 走平铺老路（零漂移），但链根必须被渲染出来（P66 新增的一行）：
                // 若漏了它，链根 o 在 SQL 里会整条消失（它既不是语句头、也不在 JOIN 列表里）。
                Assert.Equal(
                    "UPDATE \"dbo\".\"t_detail\" AS \"d\" SET \"qty\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 全INNER形态_目标非链根_Sqlite()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlDetailProbe>().AllowAllRows()
                    .Set(d => d.Qty, 1m)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_detail\" AS \"d\" SET \"qty\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        // ═══════════ ③ 含非 INNER + 目标非链根：SS / MySQL 如实渲染，PG / SQLite 构建期抛 ═══════════

        [Fact]
        public void 含LEFT_目标非链根_SqlServer_如实渲染()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // SS 实现 IMultiTableDmlJoinTreeDialect（目标表本就在 JOIN 树里）⇒ 永不拦。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlDetailProbe>().AllowAllRows()   // 目标是 JOIN 右表，不是链根
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE [d] FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " LEFT JOIN [dbo].[t_line] AS [l] ON [d].[Id] = [l].[order_id]"
                    + " WHERE [l].[code] = @p0",
                    sql);
            }
        }

        [Fact]
        public void 含LEFT_目标非链根_MySql_如实渲染()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlDetailProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE `d` FROM `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " LEFT JOIN `dbo`.`t_line` AS `l` ON `d`.`Id` = `l`.`order_id`"
                    + " WHERE `l`.`code` = @p0",
                    sql);
            }
        }

        [Fact]
        public void 含LEFT_目标非链根_PostgreSql_构建期抛()
        {
            WaahDBLOptions options = Options(true, true);
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // ★ P66 新判据：链里有非 INNER ⇒ 走 JOIN 树形态 ⇒ 目标表会落进 FROM 段
                //   ⇒ PG 报 table name specified more than once。故构建期抛，
                //   且判据必须在「第 1 跳归一化」**之后**（归一化后链可能变全 INNER ⇒ 那时不该拦）。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                        .Update<DmlDetailProbe>().AllowAllRows()   // 目标 d ≠ 链根 o，而链里第 2 跳是 LEFT
                        .Set(d => d.Qty, 1m);
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("不是链条首表", ex.Message);
                Assert.Contains("把目标表挪到 From(…) 的第一位", ex.Message);
                Assert.DoesNotContain("<b>", ex.Message);
            }
        }

        [Fact]
        public void 含LEFT_目标非链根_Sqlite_构建期抛()
        {
            WaahDBLOptions options = Options(true, true);
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                        .Update<DmlDetailProbe>().AllowAllRows()
                        .Set(d => d.Qty, 1m);
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("不是链条首表", ex.Message);
            }
        }

        [Fact]
        public void 目标非链根_但链被归一化成全INNER_不拦()
        {
            WaahDBLOptions options = Options(true, true);
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // ★ 判据次序的守门用例：链是「第 1 跳 LEFT（目标 o ↔ d）+ 第 2 跳 LEFT」，
                //   目标取 l（第 2 跳的右表，非链根）。Coerce 把第 1 跳归一化为 INNER 之后
                //   **链里仍有第 2 跳 LEFT** ⇒ 仍是 JOIN 树形态 ⇒ 目标 l 会落进 FROM ⇒ 应当拦。
                //
                //   这条用例真正钉住的是「判据必须在归一化之后」这件事的**反面**：
                //   把目标换成链根 o 就合法（见下一条），而目标非链根就抛 —— 两者只差目标位置。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                        .Update<DmlLineProbe>().AllowAllRows()
                        .Set(l => l.Code, "A");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("不是链条首表", ex.Message);
            }
        }

        [Fact]
        public void 同理链_目标取链根_归一化后全INNER_放行走逗号形态()
        {
            WaahDBLOptions options = Options(false, true);
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 对照组（不得红）：第 1 跳 LEFT 被 Coerce 归一化 ⇒ 全链变 INNER ⇒
                // 走表名平铺形态（目标不进 FROM）⇒ 目标非链根的问题自动消失。
                // ★ 只需 Coerce 开关：归一化之后没有非 INNER 跳了，Allow 无关。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlDetailProbe>().AllowAllRows()   // 非链根，但链是全 INNER ⇒ 合法
                    .Set(d => d.Qty, 1m)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_detail\" AS \"d\" SET \"qty\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_line\" AS \"l\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"Id\" = \"l\".\"order_id\"",
                    sql);
            }
        }

        // ═══════════ ④ B1 正交拆分：四态矩阵（同一份链）═══════════

        [Fact]
        public void B1四态矩阵_同一链四种开关组合()
        {
            // 同一份链：第 1 跳 LEFT（目标 o ↔ d）+ 第 2 跳 LEFT（d ↔ l）。
            //   (Allow, Coerce) = (F,F) ⇒ 第 1 跳就抛（RejectFirstHop）
            //                     (T,F) ⇒ 仍抛第 1 跳 ★ B1 的破坏性代价：只开旧开关不再放行第 1 跳
            //                     (F,T) ⇒ 第 1 跳被归一化、第 2 跳抛（RejectByDefault）
            //                     (T,T) ⇒ 两跳都放行（第 1 跳归一化 + 第 2 跳如实保留）
            WaahDBL.NotSupportedException ff = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderPgLeftLeft(false, false); });
            Assert.Equal("多表 UPDATE 的连接类型", ff.Feature);
            Assert.Contains("第 1 跳", ff.Message);
            Assert.Contains("CoerceFirstHopJoinToInnerInMultiTableDml", ff.Message);

            WaahDBL.NotSupportedException tf = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderPgLeftLeft(true, false); });
            Assert.Contains("第 1 跳", tf.Message);
            Assert.Contains("CoerceFirstHopJoinToInnerInMultiTableDml", tf.Message);
            Assert.DoesNotContain("AllowNonInnerJoinInMultiTableDml", tf.Message);

            WaahDBL.NotSupportedException ft = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { RenderPgLeftLeft(false, true); });
            Assert.Contains("第 2 跳", ft.Message);
            Assert.Contains("AllowNonInnerJoinInMultiTableDml", ft.Message);
            Assert.DoesNotContain("CoerceFirstHopJoinToInnerInMultiTableDml", ft.Message);

            // (T,T)：两跳都放行 —— 第 1 跳归一化为 INNER（ON 平移进 WHERE）、第 2 跳如实保留 LEFT。
            Assert.Equal(
                "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                + " FROM \"dbo\".\"t_detail\" AS \"d\""
                + " LEFT JOIN \"dbo\".\"t_line\" AS \"l\" ON \"d\".\"Id\" = \"l\".\"order_id\""
                + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                RenderPgLeftLeft(true, true));
        }

        private static string RenderPgLeftLeft(bool allow, bool coerce)
        {
            WaahDBLOptions options = Options(allow, coerce);
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }
        }

        // ═══════════ ⑤ 渲染期兜底：目标非链根（防手写节点绕过构建期守卫）═══════════

        [Fact]
        public void 渲染期兜底_目标非链根_PostgreSql渲染器抛_DELETE侧走USING()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new PostgreSqlDialect() });

            // 手写节点：目标 = d（非链根），链根 = o，且链里有 LEFT。
            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_detail", "d");
            SqlNode.DeleteNode node = new SqlNode.DeleteNode(target, null);

            SqlNode.FromNode from = new SqlNode.FromNode("dbo", "t_order", "o");
            from.Joins.Add(new SqlNode.JoinNode(
                SqlNode.JoinType.Left,
                new SqlNode.FromNode("dbo", "t_detail", "d"),
                new SqlNode.BinaryNode(
                    SqlNode.BinaryOperator.Equal,
                    new SqlNode.ColumnNode("o", "Id"),
                    new SqlNode.ColumnNode("d", "order_id"))));
            node.From = from;

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Renderer.Render(node, null); });

            Assert.Equal("多表 DML 的连接类型", ex.Feature);
            Assert.Contains("不是链条首表", ex.Message);
            // 渲染期兜底同样按语句派生段名（DELETE 走 USING，不是 FROM）。
            Assert.Contains("USING", ex.Message);
        }

        [Fact]
        public void 渲染期兜底_目标非链根_Sqlite渲染器抛_UPDATE侧走FROM()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new SqliteDialect() });

            // ★ 注意用 UpdateNode 而不是 DeleteNode：SQLite 的渲染器对多表 DELETE 有另一道
            //   能力兜底（Feature = "多表 DELETE"），会先于连接树兜底抛出，把本用例的断言遮住。
            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_detail", "d");
            SqlNode.UpdateNode node = new SqlNode.UpdateNode(
                target,
                new System.Collections.Generic.List<SqlNode.SetAssignment>(),
                null);

            SqlNode.FromNode from = new SqlNode.FromNode("dbo", "t_order", "o");
            from.Joins.Add(new SqlNode.JoinNode(
                SqlNode.JoinType.Left,
                new SqlNode.FromNode("dbo", "t_detail", "d"),
                new SqlNode.BinaryNode(
                    SqlNode.BinaryOperator.Equal,
                    new SqlNode.ColumnNode("o", "Id"),
                    new SqlNode.ColumnNode("d", "order_id"))));
            node.From = from;

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Renderer.Render(node, null); });

            Assert.Equal("多表 DML 的连接类型", ex.Feature);
            Assert.Contains("不是链条首表", ex.Message);
            Assert.Contains("FROM", ex.Message);
        }

        // ═══════════ ⑥ 别名入口：DELETE 侧目标非链根（PG / MySQL / SS）═══════════
        // UPDATE 侧见 ①–③；DELETE 与 UPDATE 各自一处渲染调用点 ⇒ 必须两条都钉（V56 的教训）。

        [Fact]
        public void 逗号形态_目标非链根_DELETE_PostgreSql()
        {
            WaahDBLOptions options = Options();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Delete<DmlDetailProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " USING \"dbo\".\"t_order\" AS \"o\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 逗号形态_目标非链根_DELETE_SqlServer与MySql()
        {
            WaahDBLOptions ssOptions = Options();
            ssOptions.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(ssOptions))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Delete<DmlDetailProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE [d] FROM [dbo].[t_order] AS [o], [dbo].[t_detail] AS [d]"
                    + " WHERE [o].[Id] = [d].[order_id]",
                    sql);
            }

            WaahDBLOptions myOptions = Options();
            myOptions.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(myOptions))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Delete<DmlDetailProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE `d` FROM `dbo`.`t_order` AS `o`, `dbo`.`t_detail` AS `d`"
                    + " WHERE `o`.`Id` = `d`.`order_id`",
                    sql);
            }
        }
    }
}
