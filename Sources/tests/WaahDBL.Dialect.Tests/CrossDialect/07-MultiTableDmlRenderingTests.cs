using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 多表 UPDATE / DELETE 的跨方言渲染（主计划 §5.2.2 / §5.3.2）。
    /// 验证三种方言家族（SqlServer / PostgreSql / MySql）的不同语法，以及 Oracle/SQLite 的抛异常。
    /// </summary>
    public class MultiTableDmlRenderingTests
    {
        // ─────────── SQL Server（UPDATE…SET…FROM…JOIN / DELETE…FROM…JOIN）───────────

        [Fact]
        public void SqlServer_多表Update_渲染FROM_JOIN()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;


                // 目标位只写别名：T-SQL 不认 `UPDATE [dbo].[t_order] AS [o]`（Msg 156，
                // 目标位语法是 { table_alias | <object> | … }，别名只能由 FROM 段定义），
                // 表引用由紧随其后的 FROM 段承担。
                Assert.Equal(
                    "UPDATE [o] SET [o].[status] = @p0"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p1",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_多表Delete_渲染DELETE_FROM_JOIN()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                      "DELETE [o] FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p0",
                    sql);
            }
        }

        // ─────────── PostgreSQL（UPDATE…SET…FROM…WHERE / DELETE…USING…WHERE）───────────

        [Fact]
        public void PostgreSql_多表Update_渲染FROM_WHERE_Join条件平移()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                // PG 无 UPDATE…JOIN：Join 的 ON 条件平移到 WHERE，FROM 只罗列关联表。
                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"d\".\"qty\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_渲染USING()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                    + " USING \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"d\".\"qty\" = @p0 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        // ─────────── MySQL（UPDATE…JOIN…SET / DELETE…FROM…JOIN）───────────

        [Fact]
        public void MySql_多表Update_渲染JOIN在SET前()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                // MySQL 的 JOIN 在 SET 之前。
                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " SET `o`.`status` = @p0"
                    + " WHERE `d`.`qty` = @p1",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Delete_渲染DELETE_FROM_JOIN()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE `o` FROM `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " WHERE `d`.`qty` = @p0",
                    sql);
            }
        }

        // ─────────── SQLite（UPDATE…FROM…WHERE，PG 风格 / DELETE 抛异常）───────────

        [Fact]
        public void Sqlite_多表Update_渲染PG风格FROM_WHERE()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"d\".\"qty\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Delete_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // P21：抛点已前移到**构建期**（.Delete<T>() 那一刻），不再是 ToRendered() ——
                // 兜底断言随之改为「构建期拦下」。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Contains("SupportsMultiTableDelete", ex.Message);
                // ★ P67b 主句（整句一起断 ⇒ 同时锁住「方言」前缀 + 方言名派生 + 措辞）：
                //   不再用有歧义的「多表 DELETE」（"多表"会被读成"一次删多张表"，
                //   MySQL 的 DELETE t1, t2 正是那个语义）。
                Assert.Contains("方言 Sqlite 不支持联表 DELETE", ex.Message);
            }
        }

        // ─────────── Oracle（全不支持，抛异常）───────────

        [Fact]
        public void Oracle_多表Update_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Contains("SupportsMultiTableUpdate", ex.Message);
                // ★ P67b 主句（整句一起断 ⇒ 同时锁住「方言」前缀 + 方言名派生 + 措辞）。
                Assert.Contains("方言 Oracle 不支持联表 UPDATE", ex.Message);
            }
        }

        [Fact]
        public void Oracle_多表Delete_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Contains("SupportsMultiTableDelete", ex.Message);
                // ★ P67b 主句（整句一起断 ⇒ 同时锁住「方言」前缀 + 方言名派生 + 措辞）。
                // ★★ 「方言名派生」的守门断言：这条守卫由 Oracle 与 SQLite **共用**
                //   （两家 SupportsMultiTableDelete 都是 false）⇒ 方言名必须按 Dialect.Name 派生、
                //   不能写死。若哪天有人把它写成 "SQLite"，Oracle 用户会收到一条谎话，本断言立刻红。
                Assert.Contains("方言 Oracle 不支持联表 DELETE", ex.Message);
            }
        }

        // ─────────── P21：渲染期兜底仍在（防绕过构建期门禁）───────────
        // 构建期门禁走的是「能力位」，用户若手改方言的静态单例 Capacity 绕过它，
        // 渲染器必须仍然拦下 —— 与 SqliteRenderer.RenderApply 的口径一致：
        // 渲染期抛是**最后一道防线**，不是主要否决点。

        /// <summary>
        /// 直接喂给渲染器一条多表 DML 语句节点（跳过 API 层门禁）——
        /// 渲染器必须自己拦下，不能产非法 SQL。走 <c>IQueryRenderer</c> 公共契约。
        /// <para>
        /// 本用例 <b>不经过任何 builder</b>：手工构造 <c>UpdateNode</c> 并把 <c>From</c>
        /// 置为非 null（= 多表形态）。这模拟的正是「用户手改方言的静态单例绕过构建期门禁」
        /// 之后会被渲染器接住的那一段 —— 兜底不能因为门禁前移就被删掉。
        /// </para>
        /// </summary>
        [Fact]
        public void 渲染期兜底_Oracle渲染器直接收到多表Update节点_仍抛()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new OracleDialect() });

            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_order", "o");
            SqlNode.UpdateNode node = new SqlNode.UpdateNode(
                target,
                new System.Collections.Generic.List<SqlNode.SetAssignment>(),
                null);
            node.From = new SqlNode.FromNode("dbo", "t_order", "o");

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Renderer.Render(node, null); });

            // ★ P67b：渲染期兜底主句改为「联表 UPDATE」（消歧：不是"一次改多张表"）。
            Assert.Contains("当前方言 Oracle 不支持联表 UPDATE", ex.Message);
        }

        /// <summary>同上：SQLite 的渲染器对多表 DELETE 也必须是最后一道防线。</summary>
        [Fact]
        public void 渲染期兜底_Sqlite渲染器直接收到多表Delete节点_仍抛()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new SqliteDialect() });

            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_order", "o");
            SqlNode.DeleteNode node = new SqlNode.DeleteNode(target, null);
            node.From = new SqlNode.FromNode("dbo", "t_order", "o");

            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Renderer.Render(node, null); });

            // ★ P67b：渲染期兜底主句改为「联表 DELETE」（消歧：不是"一次删多张表"）。
            Assert.Contains("当前方言 Sqlite 不支持联表 DELETE", ex.Message);
        }

        // ─────────── 逗号形态（一张 JOIN 都不调，关联条件全在 Where 里）───────────
        // 上面各条都是 JOIN 形态。逗号形态此前在 DML 侧没有任何覆盖，
        // 而它恰恰是「From 声明了却没接入的表被静默丢弃」的现场：
        // 关联表必须先真的出现在 FROM 里，SQL 才可能跑通（否则引用它报 Msg 4104）。

        [Fact]
        public void SqlServer_多表Update_逗号形态_渲染FROM逗号列表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId && d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[status] = @p0"
                    + " FROM [dbo].[t_order] AS [o], [dbo].[t_detail] AS [d]"
                    + " WHERE [o].[Id] = [d].[order_id] AND [d].[qty] = @p1",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Update_逗号形态_表引用逗号列表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId && d.Qty == 0)
                    .ToRendered().Sql;

                // MySQL 的表引用列表排在 SET 之前（与 JOIN 形态同一语序）。
                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`, `dbo`.`t_detail` AS `d`"
                    + " SET `o`.`status` = @p0"
                    + " WHERE `o`.`Id` = `d`.`order_id` AND `d`.`qty` = @p1",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_逗号形态_FROM逗号列表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId && d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"qty\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Update_逗号形态_FROM逗号列表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId && d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"qty\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_逗号形态_USING逗号列表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId && d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                    + " USING \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"qty\" = @p0",
                    sql);
            }
        }

        // ─────────── P60：跨表 Set 值表达式（V9 §4.2 / D6 的欠账）───────────
        // `Set<TMember, T1…>` 让 SET 右侧能引用别的表：`SET o.x = o.x - d.y`。
        // 与既有两个 Set 的分工靠「值 lambda 的 arity」天然区分：
        //   常量   → Set<TMember>(col, value)
        //   自引用 → Set<TMember>(col, Expression<Func<TTarget,TMember>>)    ← 1 个形参
        //   跨表   → Set<TMember, T1…>(col, Expression<Func<TTarget,T1…,TMember>>) ← ≥2 个形参
        // 值 lambda 的第 1 个形参恒为目标表（由 SetCore 写死的位置类型序列保证），
        // 形参名即 From(…) 的别名 —— 与 Where 同一套规则，写反/越界都在构建期抛。
        // 五方言支持面由既有 SupportsMultiTableUpdate 覆盖，**不新增能力位**。

        [Fact]
        public void SqlServer_多表Update_跨表Set值表达式()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[Id] = [d].[order_id]"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p0",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_多表Update_跨表Set值表达式_双表引用_零泛型实参()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 值 lambda 同时引用目标表与源表；形参全标注 ⇒ 零泛型实参也能编译。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Id, (DmlOrderProbe o, DmlDetailProbe d) => o.Id + d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[Id] = [o].[Id] + [d].[order_id]"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p0",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_跨表Set值表达式()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                // PG 的 UPDATE 列名前不带表限定（目标表已由 `AS "o"` 锁定）。
                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"Id\" = \"d\".\"order_id\""
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"d\".\"qty\" = @p0 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Update_跨表Set值表达式()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " SET `o`.`Id` = `d`.`order_id`"
                    + " WHERE `d`.`qty` = @p0",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Update_跨表Set值表达式()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"Id\" = \"d\".\"order_id\""
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"d\".\"qty\" = @p0 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void 多表Update_跨表Set_与既有常量重载混用()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 常量重载与跨表重载同链混用，赋值顺序 = 调用顺序，参数编号共用。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId)
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[status] = @p0, [o].[Id] = [d].[order_id]"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p1",
                    sql);
            }
        }

        [Fact]
        public void 多表Update_跨表Set_首参非目标表_构建期抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 值 lambda 写成 (d, o) ⇒ 第 1 个形参落到源表上。
                // 位置类型序列的第 1 位写死为目标表 TTarget ⇒ 当场抛，不静默改错列。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set<int, DmlOrderProbe>(o => o.Id, (d, o) => o.Id);
                });

                Assert.Equal("别名空间", ex.Feature);
                Assert.Contains("Set 的第 1 个泛型实参", ex.Message);
            }
        }

        [Fact]
        public void 多表Update_跨表Set_形参名越界_构建期抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set<int, DmlDetailProbe>(o => o.Id, (o, x) => x.OrderId);
                });

                Assert.Equal("别名空间", ex.Feature);
                Assert.Contains("Set 的 lambda 参数 x", ex.Message);
            }
        }

        [Fact]
        public void Oracle_多表Update_跨表Set值表达式_抛异常()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 能力位 SupportsMultiTableUpdate = false 先行拦截，
                // 跨表 Set 在 Oracle 上不会走到渲染 —— 与单表常量 Set 同一条出路。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set<int, DmlDetailProbe>(o => o.Id, (o, d) => d.OrderId);
                });

                Assert.Equal("多表 UPDATE", ex.Feature);
            }
        }

        // ─────────── V55 · 三表形态（补 V54 遗留的金样空缺）───────────
        // 两表金样只能覆盖「第 0 跳」；三表才能同时验证
        // 「JOIN 链多跳的渲染顺序」与「后续跳的连接类型怎么处理」。

        [Fact]
        public void SqlServer_多表Update_逗号形态_三表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>(
                        (o, d, l) => o.Id == d.OrderId && d.Id == l.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[status] = @p0"
                    + " FROM [dbo].[t_order] AS [o], [dbo].[t_detail] AS [d], [dbo].[t_line] AS [l]"
                    + " WHERE [o].[Id] = [d].[order_id] AND [d].[Id] = [l].[order_id]",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Update_逗号形态_三表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>(
                        (o, d, l) => o.Id == d.OrderId && d.Id == l.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`, `dbo`.`t_detail` AS `d`, `dbo`.`t_line` AS `l`"
                    + " SET `o`.`status` = @p0"
                    + " WHERE `o`.`Id` = `d`.`order_id` AND `d`.`Id` = `l`.`order_id`",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_逗号形态_三表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>(
                        (o, d, l) => o.Id == d.OrderId && d.Id == l.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"t_line\" AS \"l\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"Id\" = \"l\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Update_逗号形态_三表()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>(
                        (o, d, l) => o.Id == d.OrderId && d.Id == l.OrderId)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"t_line\" AS \"l\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\" AND \"d\".\"Id\" = \"l\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_JOIN形态_三表_全INNER_ON平移进WHERE()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 全 INNER ⇒ 保持历史骨架（逗号 + ON 全部平移），输出逐字节不变。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"t_line\" AS \"l\""
                    + " WHERE \"l\".\"code\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\""
                    + " AND \"d\".\"Id\" = \"l\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Update_JOIN形态_三表_全INNER_ON平移进WHERE()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"t_line\" AS \"l\""
                    + " WHERE \"l\".\"code\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\""
                    + " AND \"d\".\"Id\" = \"l\".\"order_id\"",
                    sql);
            }
        }

        // ─────────── V55 · 非 INNER 连接的方言分野 ───────────
        // P62 探针实测：SS / MySQL 的多表 DML 里目标表<b>就是 JOIN 树的左端</b>，
        // LEFT JOIN 被如实渲染；PG / SQLite 没有 JOIN 语法（目标表不能进 FROM、ON 只能平移进 WHERE），
        // LEFT 会被静默降级成 INNER —— 同一份 C# 链，换方言后结果集悄悄变小。
        // 默认策略：**在该方言上直接拦**（WaahDBLOptions.AllowNonInnerJoinInMultiTableDml = false）。

        [Fact]
        public void SqlServer_多表Update_LeftJoin_如实保留连接类型()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // SS 的目标表在 FROM 的 JOIN 树里，LEFT 是原样输出 —— 无需任何开关。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE [o] SET [o].[status] = @p0"
                    + " FROM [dbo].[t_order] AS [o]"
                    + " LEFT JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " WHERE [d].[qty] = @p1",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Update_LeftJoin_如实保留连接类型()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE `dbo`.`t_order` AS `o`"
                    + " LEFT JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " SET `o`.`status` = @p0"
                    + " WHERE `d`.`qty` = @p1",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_LeftJoin_默认构建期拦下()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 默认开关关闭：LEFT 一旦平移进 WHERE 就变成 INNER（语义改写），
                // 故在 .Update<T>() 那一刻抛，不产出一条"跑得通但结果集悄悄变了"的 SQL。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set(o => o.Status, "Refunded");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("LEFT JOIN", ex.Message);
            }
        }

        [Fact]
        public void Sqlite_多表Update_LeftJoin_第1跳默认构建期拦下_且指向Coerce开关()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set(o => o.Status, "Refunded");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                // ★ P66（B1 正交拆分）：这条链只跳一步，就是「第 1 跳」（目标表 ↔ 第一张关联表）——
                //   它由**独立开关** CoerceFirstHopJoinToInnerInMultiTableDml 授权，
                //   与管后续跳的 AllowNonInnerJoinInMultiTableDml 正交、互不代偿。
                //   文案必须指向真正有用的那一个：若还写 Allow…，用户照做照样抛（P66 的破坏性变更）。
                Assert.Contains("CoerceFirstHopJoinToInnerInMultiTableDml", ex.Message);
                Assert.Contains("第 1 跳", ex.Message);
                Assert.DoesNotContain("AllowNonInnerJoinInMultiTableDml", ex.Message);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_LeftJoin_默认构建期拦下()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // DELETE 侧与 UPDATE 共用同一条守卫（PG 的多表 DELETE 是支持的，故能走到这道门）。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Equal("多表 DELETE 的连接类型", ex.Feature);
            }
        }

        // ─────────── V55 · 开关打开 = 按真实 JOIN 类型渲染 ───────────

        [Fact]
        public void PostgreSql_多表Update_开开关_三表LEFT_渲染JOIN树()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 第 1 跳 INNER（目标表 ↔ d，平移进 WHERE）+ 第 2 跳 LEFT（留在 JOIN 树上）。
                // 该形态 PG 能完整表达：FROM 里是 d LEFT JOIN l，目标表只通过 WHERE 与 d 相连。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " LEFT JOIN \"dbo\".\"t_line\" AS \"l\" ON \"d\".\"Id\" = \"l\".\"order_id\""
                    + " WHERE \"l\".\"code\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Update_开开关_三表LEFT_渲染JOIN树()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " LEFT JOIN \"dbo\".\"t_line\" AS \"l\" ON \"d\".\"Id\" = \"l\".\"order_id\""
                    + " WHERE \"l\".\"code\" = @p1 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Update_开开关_第1跳LEFT_自动转INNER_与显式INNER逐字相同()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;
            // ★ P66（B1 正交拆分）：本链只跳一步 = 第 1 跳 ⇒ 真正放行它的是 Coerce 开关。
            //   只开旧开关会**抛**（RejectFirstHop）—— 这正是 B1 的破坏性代价，由
            //   「只开旧开关_第1跳LEFT_仍抛_文案指向Coerce」那条用例正面钉住。
            options.CoerceFirstHopJoinToInnerInMultiTableDml = true;

            string fromLeft;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // V59（P65）：开关解决的是"渲染器要不要保留连接类型"，解决不了方言的物理限制 ——
                // 第 1 跳的左端是目标表，而目标表不能进 FROM（PG 报 table name specified more than once），
                // 该跳只能由 WHERE 表达（必然 INNER 语义）。Coerce 开关开启 = 用户显式接受这一降级
                // ⇒ 构建期把该跳归一化为 INNER，不再抛错。
                fromLeft = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            string fromInner;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                fromInner = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            Assert.Equal(
                "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                + " FROM \"dbo\".\"t_detail\" AS \"d\""
                + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                fromLeft);

            // ★ 「自动转 INNER」的定义：两条链必须逐字同形。
            //   这不是文案游戏 —— 归一化真的把第 1 跳换成了 INNER 节点，渲染器走的是同一条路。
            Assert.Equal(fromInner, fromLeft);
        }

        [Fact]
        public void PostgreSql_多表Update_开开关_后续跳ON引用目标表_仍抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 第 2 跳的 ON 引用目标表 o —— 但 o 不在 FROM 里（只有 d、l 在），
                // PG 的 JOIN…ON 只能引用 FROM 中已出现的表 ⇒ 该连接树写不出来，构建期拦。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlOrderProbe, DmlLineProbe>((o, l) => o.Id == l.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set(o => o.Status, "Refunded");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("引用了目标表", ex.Message);
                // ★ P65：原先由「第 1 跳仍抛」用例覆盖的 UPDATE 侧骨架名 / 段名断言，改挂到这条
                //   （RejectOnReferencesTarget 模板同样按语句派生）。
                Assert.Contains("UPDATE…FROM", ex.Message);
                Assert.Contains("FROM 列表", ex.Message);
            }
        }

        [Fact]
        public void SqlServer_多表Update_开关开与关_输出完全一致()
        {
            WaahDBLOptions off = new WaahDBLOptions();
            off.Dialect = new SqlServerDialect();

            WaahDBLOptions on = new WaahDBLOptions();
            on.Dialect = new SqlServerDialect();
            on.AllowNonInnerJoinInMultiTableDml = true;

            string a;
            using (WaahDBLContext db = new WaahDBLContext(off))
            {
                a = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            string b;
            using (WaahDBLContext db = new WaahDBLContext(on))
            {
                b = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            // 开关只对"表达不出非 INNER"的方言有意义；SS 本就正确，开与关必须同形。
            Assert.Equal(a, b);
        }

        // ─────────── V55 · 渲染期兜底（防绕过构建期门禁）───────────
        // 与 P21 的两条同型：构建期门禁是主否决点，渲染器必须仍是最后一道防线 ——
        // 用户手写节点（内部 API）或手改方言时，不能产出目标库解析不了的 SQL。

        [Fact]
        public void 渲染期兜底_PostgreSql渲染器收到非INNER首跳_仍抛()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new PostgreSqlDialect() });

            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_order", "o");
            SqlNode.UpdateNode node = new SqlNode.UpdateNode(
                target,
                new System.Collections.Generic.List<SqlNode.SetAssignment>(),
                null);

            // 第 0 跳就是 LEFT（目标表 ↔ 第一张关联表）—— 该方言的 UPDATE…FROM 写不出来。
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
            Assert.Contains("第 1 跳", ex.Message);
        }

        [Fact]
        public void 渲染期兜底_Sqlite渲染器收到非INNER首跳_仍抛()
        {
            WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new SqliteDialect() });

            SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_order", "o");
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
        }

        // ─────────── P63 · DELETE 侧的甲形态 / 保真 / 文案（补 V55 的覆盖缺口）───────────
        // V55 给 .Delete<T>() 挂了同一条连接类型守卫，但「开关开 ⇒ 渲染 JOIN 树」只补了
        // UPDATE 的逐字金样 ⇒ DELETE 的渲染分支处于「有实现、无证据」状态（V47 的教训）。
        // 本节把三类一并钉住：甲形态金样 · SS/MySQL 保真 · 仍抛（含文案契约）。

        [Fact]
        public void PostgreSql_多表Delete_开开关_三表LEFT_渲染JOIN树()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // PG 的 USING 段与 SELECT 的 FROM 段同语法（官方原文：This uses the same syntax as
                // the FROM clause of a SELECT statement）⇒ 非 INNER 连接在 DELETE 上同样能如实表达。
                // 与 UPDATE…FROM 完全同形，只换了段关键字与语句头 ⇒ 甲形态不是 UPDATE 专属。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                    + " USING \"dbo\".\"t_detail\" AS \"d\""
                    + " LEFT JOIN \"dbo\".\"t_line\" AS \"l\" ON \"d\".\"Id\" = \"l\".\"order_id\""
                    + " WHERE \"l\".\"code\" = @p0 AND \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_开开关_第1跳LEFT_自动转INNER_与显式INNER逐字相同()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;
            // ★ P66（B1）：本链只跳一步 = 第 1 跳 ⇒ 放行它的是 Coerce 开关，不是 Allow。
            options.CoerceFirstHopJoinToInnerInMultiTableDml = true;

            string fromLeft;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // V59（P65）：DELETE 与 UPDATE 挂的是同一条守卫 ⇒ 第 1 跳同样归一化为 INNER。
                // 段名不同（DELETE 走 USING），但「目标表不能进关联表列表」这一物理限制与 FROM 同款。
                fromLeft = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .ToRendered().Sql;
            }

            string fromInner;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                fromInner = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .ToRendered().Sql;
            }

            Assert.Equal(
                "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                + " USING \"dbo\".\"t_detail\" AS \"d\""
                + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                fromLeft);
            Assert.Equal(fromInner, fromLeft);
        }

        [Fact]
        public void Sqlite_多表Update_开开关_第1跳LEFT_自动转INNER_与显式INNER逐字相同()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;
            // ★ P66（B1）：本链只跳一步 = 第 1 跳 ⇒ 放行它的是 Coerce 开关。
            options.CoerceFirstHopJoinToInnerInMultiTableDml = true;

            string fromLeft;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // SQLite 与 PG 挂同一条守卫（SQLite 的 UPDATE…FROM 本就照 PG 形态设计：
                // 官方原文 "strives to be compatible with PostgreSQL"）⇒ 第 1 跳同样归一化为 INNER。
                fromLeft = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            string fromInner;
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                fromInner = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;
            }

            Assert.Equal(
                "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                + " FROM \"dbo\".\"t_detail\" AS \"d\""
                + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                fromLeft);
            Assert.Equal(fromInner, fromLeft);
        }

        [Fact]
        public void PostgreSql_多表Update_开开关_第1跳LEFT_归一化只动第1跳_后续跳LEFT仍保留()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;
            // ★ P66（B1）：两个开关同时开 —— 第 1 跳由 Coerce 归一化，后续跳由 Allow 如实保留。
            //   这正是 B1 四态矩阵里的 (T,T) 格；本用例是它的"混合链"证据。
            options.CoerceFirstHopJoinToInnerInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 守门用例：归一化只作用于第 1 跳（目标表 ↔ 第一张关联表），后续跳的连接类型必须原样保留。
                // 若将来把归一化写成"把整条链的非 INNER 全抹掉"，这条会红。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Update<DmlOrderProbe>().AllowAllRows()
                    .Set(o => o.Status, "Refunded")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" AS \"o\" SET \"status\" = @p0"
                    + " FROM \"dbo\".\"t_detail\" AS \"d\""
                    + " LEFT JOIN \"dbo\".\"t_line\" AS \"l\" ON \"d\".\"Id\" = \"l\".\"order_id\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_默认拦_出路指向Delete_且不含文档标记()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 默认（开关关）：第 2 跳 LEFT ⇒ 构建期直接否决（RejectByDefault 这条路）。
                // 它与「开关开 + 后续跳 ON 引用目标表」（RejectOnReferencesTarget）是两套模板，故两处都要钉。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Equal("多表 DELETE 的连接类型", ex.Feature);
                Assert.Contains("目标表不能进 USING", ex.Message);
                Assert.Contains(".Delete<T>()", ex.Message);
                Assert.DoesNotContain(".Update<T>()", ex.Message);
                Assert.DoesNotContain("<b>", ex.Message);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_开开关_后续跳ON引用目标表_仍抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 第 2 跳的 ON 引用目标表 o —— 但 o 不在 USING 里，JOIN 的 ON 引用不到它。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlOrderProbe, DmlLineProbe>((o, l) => o.Id == l.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Equal("多表 DELETE 的连接类型", ex.Feature);
                Assert.Contains("引用了目标表", ex.Message);
                // ★ P63 修：骨架名按语句派生（DELETE…USING），不再是无条件写 UPDATE…FROM。
                Assert.Contains("DELETE…USING", ex.Message);
                Assert.Contains("USING 列表", ex.Message);
            }
        }

        [Fact]
        public void PostgreSql_多表Delete_全INNER_开关开与关_输出完全一致()
        {
            string off = RenderPgDeleteAllInner(false);
            string on = RenderPgDeleteAllInner(true);

            // 零漂移保证（DELETE 侧）：全 INNER / 逗号形态一律走老路（逗号列表 + ON 全平移）。
            Assert.Equal(off, on);
            Assert.Equal(
                "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                + " USING \"dbo\".\"t_detail\" AS \"d\", \"dbo\".\"t_line\" AS \"l\""
                + " WHERE \"l\".\"code\" = @p0 AND \"o\".\"Id\" = \"d\".\"order_id\""
                + " AND \"d\".\"Id\" = \"l\".\"order_id\"",
                off);
        }

        private static string RenderPgDeleteAllInner(bool allowNonInner)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            options.AllowNonInnerJoinInMultiTableDml = allowNonInner;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                return db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .InnerJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;
            }
        }

        [Fact]
        public void SqlServer_多表Delete_LeftJoin_如实保留连接类型()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // SS 实现 IMultiTableDmlJoinTreeDialect（目标表就是 JOIN 树左端）⇒ 永不拦，
                // 且 DELETE 侧「开关开」与「关」都走这一条（开关对 SS 无影响）。
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE [o] FROM [dbo].[t_order] AS [o]"
                    + " INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]"
                    + " LEFT JOIN [dbo].[t_line] AS [l] ON [d].[Id] = [l].[order_id]"
                    + " WHERE [l].[code] = @p0",
                    sql);
            }
        }

        [Fact]
        public void MySql_多表Delete_LeftJoin_如实保留连接类型()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new MySqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                string sql = db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .Where<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>((o, d, l) => l.Code == "A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE `o` FROM `dbo`.`t_order` AS `o`"
                    + " INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id`"
                    + " LEFT JOIN `dbo`.`t_line` AS `l` ON `d`.`Id` = `l`.`order_id`"
                    + " WHERE `l`.`code` = @p0",
                    sql);
            }
        }

        [Fact]
        public void SqlServer_多表Delete_第1跳LEFT_如实渲染_而PostgreSql转INNER()
        {
            // 同一条链（第 1 跳就是 LEFT，即目标表与第一张关联表之间）在两家方言上的分岔 ——
            // 这是「方言分组」判据在 DELETE 侧的正面证据：
            //   SS：目标表就在 JOIN 树左端 ⇒ DELETE o FROM o LEFT JOIN d 合法，如实渲染（LEFT 原样保留）；
            //   PG（V59/P65）：目标表不能进 USING ⇒ 该跳只能由 WHERE 表达（必然 INNER）
            //                  ⇒ 开关开启时归一化为 INNER（见上一节用例）。
            WaahDBLOptions ssOptions = new WaahDBLOptions();
            ssOptions.Dialect = new SqlServerDialect();

            using (WaahDBLContext ss = new WaahDBLContext(ssOptions))
            {
                string sql = ss.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE [o] FROM [dbo].[t_order] AS [o]"
                    + " LEFT JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]",
                    sql);
            }

            WaahDBLOptions pgOptions = new WaahDBLOptions();
            pgOptions.Dialect = new PostgreSqlDialect();
            pgOptions.AllowNonInnerJoinInMultiTableDml = true;
            // ★ P66（B1）：这条链只跳一步 = 第 1 跳 ⇒ 只在 Allow 打开已经不够，必须开 Coerce。
            //   也让本用例继续承担「同一份链在 SS 与 PG 上分岔」这个跨方言对照的职责。
            pgOptions.CoerceFirstHopJoinToInnerInMultiTableDml = true;

            using (WaahDBLContext pg = new WaahDBLContext(pgOptions))
            {
                string sql = pg.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Delete<DmlOrderProbe>().AllowAllRows()
                    .ToRendered().Sql;

                // 分岔点：SS 原样保留 LEFT，PG 只能降级为 INNER（该跳物理上写不出 LEFT）。
                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" AS \"o\""
                    + " USING \"dbo\".\"t_detail\" AS \"d\""
                    + " WHERE \"o\".\"Id\" = \"d\".\"order_id\"",
                    sql);
            }
        }

        [Fact]
        public void Sqlite_多表Delete_带LeftJoin_能力位先于连接类型门拦下()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.AllowNonInnerJoinInMultiTableDml = true;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 门禁次序：能力位（SupportsMultiTableDelete = false）先于连接类型守卫。
                // 次序反了的话，用户会收到一条"连接类型"的报错，而真正的病根是该方言根本没有多表 DELETE。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Delete<DmlOrderProbe>().AllowAllRows();
                });

                Assert.Equal("多表 DELETE", ex.Feature);
                Assert.Contains("SupportsMultiTableDelete", ex.Message);
                // ★ P67b 主句：走的是**构建期能力位守卫**，措辞与渲染期兜底保持一致。
                Assert.Contains("方言 Sqlite 不支持联表 DELETE", ex.Message);
            }
        }

        [Fact]
        public void 渲染期兜底_文案按语句派生_Delete指向USING_Update指向FROM()
        {
            // ★ P63 修：RenderDmlJoinTree 是 UPDATE / DELETE 共用的一段兜底，
            // 原先它无条件写「该方言的 UPDATE…FROM 里目标表不能出现在 FROM 列表中」——
            // DELETE 走的是 USING 段，报错指向了一个并不存在的段。改为按 leading 派生。
            using (WaahDBLContext db = new WaahDBLContext(new WaahDBLOptions { Dialect = new PostgreSqlDialect() }))
            {
                SqlNode.FromNode target = new SqlNode.FromNode("dbo", "t_order", "o");
                SqlNode.DeleteNode delete = new SqlNode.DeleteNode(target, null);

                SqlNode.FromNode from = new SqlNode.FromNode("dbo", "t_order", "o");
                from.Joins.Add(new SqlNode.JoinNode(
                    SqlNode.JoinType.Left,
                    new SqlNode.FromNode("dbo", "t_detail", "d"),
                    new SqlNode.BinaryNode(
                        SqlNode.BinaryOperator.Equal,
                        new SqlNode.ColumnNode("o", "Id"),
                        new SqlNode.ColumnNode("d", "order_id"))));
                delete.From = from;

                WaahDBL.NotSupportedException del = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Renderer.Render(delete, null); });

                Assert.Equal("多表 DML 的连接类型", del.Feature);
                Assert.Contains("第 1 跳", del.Message);
                Assert.Contains("DELETE…USING", del.Message);
                Assert.Contains("USING 列表", del.Message);

                SqlNode.UpdateNode update = new SqlNode.UpdateNode(
                    new SqlNode.FromNode("dbo", "t_order", "o"),
                    new System.Collections.Generic.List<SqlNode.SetAssignment>(),
                    null);

                SqlNode.FromNode from2 = new SqlNode.FromNode("dbo", "t_order", "o");
                from2.Joins.Add(new SqlNode.JoinNode(
                    SqlNode.JoinType.Left,
                    new SqlNode.FromNode("dbo", "t_detail", "d"),
                    new SqlNode.BinaryNode(
                        SqlNode.BinaryOperator.Equal,
                        new SqlNode.ColumnNode("o", "Id"),
                        new SqlNode.ColumnNode("d", "order_id"))));
                update.From = from2;

                WaahDBL.NotSupportedException upd = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Renderer.Render(update, null); });

                // 右侧回归：UPDATE 侧的文案必须原样保留（零漂移）。
                Assert.Equal("多表 DML 的连接类型", upd.Feature);
                Assert.Contains("第 1 跳", upd.Message);
                Assert.Contains("UPDATE…FROM", upd.Message);
                Assert.Contains("FROM 列表", upd.Message);
            }
        }

        [Fact]
        public void 构建期守卫文案_第1跳默认拦_UPDATE侧_出路指向Coerce开关()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();
            // ★ P66（B1）：第一个开关打开后第 1 跳不再"顺带放行"—— 它由独立开关授权。
            //   本用例走**两个开关都关**的默认路径，触发的是 RejectFirstHop 模板（V59 时该模板
            //   曾被并入 RejectByDefault，P66 重新独立出来）。模板里同样有按语句派生的骨架名 / 段名 / 终结算子。
            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                        .LeftJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set(o => o.Status, "Refunded");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                // 按语句派生的骨架名 + 段名（UPDATE ⇒ UPDATE…FROM / FROM）。
                Assert.Contains("UPDATE…FROM", ex.Message);
                Assert.Contains("目标表不能出现在 FROM 列表中", ex.Message);
                // 按语句派生的终结算子（不是硬编码 .Update<T>()）。
                Assert.Contains(".Update<T>()", ex.Message);
                Assert.DoesNotContain(".Delete<T>()", ex.Message);
                Assert.DoesNotContain("<b>", ex.Message);
                // ★ 文案契约（P66）：默认拦的文案必须指向**真正能放行它的那个开关**。
                //   写 AllowNonInnerJoinInMultiTableDml 就错了 —— 那个开关只管后续跳，照做照样抛。
                Assert.Contains("CoerceFirstHopJoinToInnerInMultiTableDml", ex.Message);
                Assert.DoesNotContain("AllowNonInnerJoinInMultiTableDml", ex.Message);
                Assert.Contains("按 INNER 处理", ex.Message);
            }
        }

        [Fact]
        public void 构建期守卫文案_后续跳默认拦_UPDATE侧_出路指向Allow开关()
        {
            // RejectByDefault 模板（后续跳）的 UPDATE 侧文案契约 —— P66 把第 1 跳拆出去之后，
            // 这条模板只剩"后续跳"一条入口，必须有专门的用例钉住它（否则该模板的 UPDATE 侧
            // 就是"有实现、无证据"）。DELETE 侧见「PostgreSql_多表Delete_默认拦_出路指向Delete…」。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new PostgreSqlDialect();

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 第 1 跳 INNER（可平移）+ 第 2 跳 LEFT ⇒ 第 1 跳过、第 2 跳被 RejectByDefault 拦。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<DmlOrderProbe, DmlDetailProbe, DmlLineProbe>("o", "d", "l")
                        .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                        .LeftJoin<DmlDetailProbe, DmlLineProbe>((d, l) => d.Id == l.OrderId)
                        .Update<DmlOrderProbe>().AllowAllRows()
                        .Set(o => o.Status, "Refunded");
                });

                Assert.Equal("多表 UPDATE 的连接类型", ex.Feature);
                Assert.Contains("目标表不能进 FROM", ex.Message);
                Assert.Contains("第 2 跳", ex.Message);
                Assert.Contains(".Update<T>()", ex.Message);
                Assert.DoesNotContain(".Delete<T>()", ex.Message);
                Assert.DoesNotContain("<b>", ex.Message);
                // 后续跳的出路是 Allow 开关 —— 与第 1 跳的 Coerce 开关正交，文案不得串线。
                Assert.Contains("AllowNonInnerJoinInMultiTableDml", ex.Message);
                Assert.DoesNotContain("CoerceFirstHopJoinToInnerInMultiTableDml", ex.Message);
            }
        }
    }
}
