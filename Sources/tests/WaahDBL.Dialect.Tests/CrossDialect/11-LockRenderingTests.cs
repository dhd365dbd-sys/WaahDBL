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
    /// 锁提示的跨方言翻译对照（主计划 §4.15；渲染表见 V50B-LockType-Definition §4）。
    /// <para>
    /// 二态：<b>输出</b> 或 <b>不渲染</b>（不支持的方言不抛错）。逐格 ——
    /// NoLock：SQL Server <c>WITH (NOLOCK)</c>，其余四家不渲染（退化 MVCC 快照读，方向更紧）；
    /// ForUpdate 族：SQL Server 表级 <c>WITH (UPDLOCK, ROWLOCK[, NOWAIT]|[READPAST])</c>，
    /// PG/MySQL <c>FOR UPDATE [OF 别名][ NOWAIT| SKIP LOCKED]</c>，
    /// Oracle <c>FOR UPDATE [OF "别名"."列"][ NOWAIT| SKIP LOCKED]</c>（V52 A3 起带列名），
    /// SQLite 不渲染。
    /// </para>
    /// <para>
    /// ★ <b>V52 批次 A</b>：本类新增三组回归 —— ① P0-b① 投影丢锁（<c>.Lock(…).Select(…)</c> 后锁必须仍在）；
    /// ② A2 多目标拼接（<c>FOR UPDATE OF "a", "b"</c> 单条，不再出 <c>FOR UPDATE FOR UPDATE</c>）；
    /// ③ A3 Oracle 的 <c>OF</c> 带列名（多表链）/ 不带列名（单表链，与裸子句等价）。
    /// </para>
    /// </summary>
    public class LockRenderingTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        // ───────────────────────── SQL Server ─────────────────────────

        [Fact]
        public void SqlServer_NoLock_渲染WithNoLock()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.NoLock)
                    .ToRendered().Sql;

                Assert.Contains("FROM [dbo].[orders] AS [o] WITH (NOLOCK)", sql);
            }
        }

        [Fact]
        public void SqlServer_ForUpdate_渲染两件套_不含HOLDLOCK()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                // ⭐ V51 删 HOLDLOCK：它「equivalent to SERIALIZABLE」会附带键范围锁，
                //    而 PG 的 FOR UPDATE 不锁范围 ⇒ 过严 ≠ 等价。
                Assert.Contains("WITH (UPDLOCK, ROWLOCK)", sql);
                Assert.DoesNotContain("HOLDLOCK", sql);
            }
        }

        [Fact]
        public void SqlServer_ForUpdateNoWait_渲染表级NOWAIT()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateNoWait)
                    .ToRendered().Sql;

                Assert.Contains("WITH (UPDLOCK, ROWLOCK, NOWAIT)", sql);
                // 等待修饰落在表级 ⇒ 语句末不应再出现 FOR UPDATE 子句。
                Assert.DoesNotContain("FOR UPDATE", sql);
            }
        }

        [Fact]
        public void SqlServer_ForUpdateSkipLocked_渲染READPAST()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateSkipLocked)
                    .ToRendered().Sql;

                Assert.Contains("WITH (UPDLOCK, ROWLOCK, READPAST)", sql);
            }
        }

        // ───────────────────────── PostgreSQL ─────────────────────────

        [Fact]
        public void PostgreSql_NoLock_不渲染()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.NoLock)
                    .ToRendered().Sql;

                // 不渲染 ⇒ 退化 MVCC 快照读，比脏读更一致（方向更紧），故安全。
                Assert.DoesNotContain("NOLOCK", sql);
                Assert.DoesNotContain("FOR UPDATE", sql);
                Assert.Contains("FROM \"dbo\".\"orders\" AS \"o\"", sql);
            }
        }

        [Fact]
        public void PostgreSql_ForUpdate_渲染ForUpdateOf()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\"", sql);
            }
        }

        [Fact]
        public void PostgreSql_ForUpdateNoWait_渲染NOWAIT()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateNoWait)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\" NOWAIT", sql);
            }
        }

        [Fact]
        public void PostgreSql_ForUpdateSkipLocked_渲染SKIP_LOCKED()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateSkipLocked)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\" SKIP LOCKED", sql);
            }
        }

        // ───────────────────────── MySQL ─────────────────────────

        [Fact]
        public void MySql_ForUpdate_渲染ForUpdateOf()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF `o`", sql);
            }
        }

        [Fact]
        public void MySql_ForUpdateSkipLocked_渲染SKIP_LOCKED()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateSkipLocked)
                    .ToRendered().Sql;

                // ★ 需 MySQL 8.0+（5.7 无 SKIP LOCKED）。
                Assert.Contains("FOR UPDATE OF `o` SKIP LOCKED", sql);
            }
        }

        // ───────────────────────── Oracle ─────────────────────────

        [Fact]
        public void Oracle_ForUpdate_渲染裸ForUpdate()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE", sql);
            }
        }

        [Fact]
        public void Oracle_ForUpdateNoWait_渲染NOWAIT()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateNoWait)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE NOWAIT", sql);
            }
        }

        // ─────────────── SQLite：不支持锁 ⇒ 不渲染（且不再抛）───────────────

        [Fact]
        public void Sqlite_NoLock_不渲染且不抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.NoLock)
                    .ToRendered().Sql;

                // ⭐ V51：不支持锁的方言一律不渲染（此前抛 NotSupportedException）。
                Assert.DoesNotContain("NOLOCK", sql);
                Assert.DoesNotContain("FOR UPDATE", sql);
            }
        }

        [Fact]
        public void Sqlite_ForUpdate_不渲染且不抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                // 省略方向为「更紧」：SQLite 写事务锁整库，竞争时报 SQLITE_BUSY，而非静默丢更新。
                Assert.DoesNotContain("FOR UPDATE", sql);
                Assert.DoesNotContain("UPDLOCK", sql);
                Assert.Contains("FROM", sql);
            }
        }

        [Fact]
        public void Sqlite_ForUpdateSkipLocked_不渲染且不抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateSkipLocked)
                    .ToRendered().Sql;

                Assert.DoesNotContain("SKIP LOCKED", sql);
                Assert.DoesNotContain("FOR UPDATE", sql);
            }
        }

        // ───────────────────────── 构建期校验 ─────────────────────────

        [Fact]
        public void Lock_未知别名_抛ArgumentException()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                Assert.Throws<ArgumentException>(() =>
                    db.From<ApplyOrder>("o").Lock("x", LockType.NoLock));
            }
        }

        [Fact]
        public void Lock_单表链_同一语句不同等待策略_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // PG/MySQL/Oracle 的 FOR UPDATE 只允许一个等待修饰 ⇒ 混用必须直接抛，不能静默吞。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdateNoWait)
                        .Lock("o", LockType.ForUpdateSkipLocked));

                Assert.Equal("锁提示", ex.Feature);
            }
        }

        [Fact]
        public void Lock_多表链_同一语句不同等待策略_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 多表链走另一条构建路径（MultiTableQueryBuilder.Lock），同一判据必须同样生效。
                //   抛点在 .Lock() 调用期，无需渲染（多表链 + Select 的投影搬运是独立缺陷 P0-b①）。
                //   ⚠️ 必须先 .Join() 建立 JOIN 节点 —— FindFromByAlias 只查 _node.From.Joins，
                //     光声明 From<T1,T2>("o","d") 还找不到 "d"（既有行为）。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                        .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                        .Lock("o", LockType.ForUpdateNoWait)
                        .Lock("d", LockType.ForUpdateSkipLocked));

                Assert.Equal("锁提示", ex.Feature);
            }
        }

        // ═════════════ V52 批次 A：投影丢锁（P0-b①）/ 多目标拼接（A2）/ Oracle OF（A3） ═════════════

        [Fact]
        public void V52_P0b1_多表链_Lock后Select_锁不丢_PG()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ P0-b①：投影节点是**另一个** SelectNode，此前搬运清单里没有锁 ⇒
                //   「.Lock(…) 之后再 .Select(…)」在 PG/MySQL/Oracle 上**一条锁都不输出**：
                //   不报错、不警告、Count 照旧。静默丢锁。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("d", LockType.ForUpdate)
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"d\"", sql);
            }
        }

        [Fact]
        public void V52_P0b1_多表链_Lock后Select_锁不丢_Oracle()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("d", LockType.ForUpdate)
                    .Select((o, d) => new { o.Id, d.Amount })
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"d\".\"Id\"", sql);
            }
        }

        [Fact]
        public void V52_A2_多目标_拼成单条OF_不出现双FOR_UPDATE_PG()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ A2：此前逐别名各调一次、每次返回**完整**子句 ⇒ 2 个别名产出
                //   「FOR UPDATE OF "o" FOR UPDATE OF "d"」（非法）。现在由方言内部 join 成一条。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("o", LockType.ForUpdate)
                    .Lock("d", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\", \"d\"", sql);
                Assert.DoesNotContain("FOR UPDATE FOR UPDATE", sql);
            }
        }

        [Fact]
        public void V52_A2_A3_多目标_Oracle_单条OF且每条带列名()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("o", LockType.ForUpdate)
                    .Lock("d", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\".\"Id\", \"d\".\"Id\"", sql);
                Assert.DoesNotContain("FOR UPDATE FOR UPDATE", sql);
            }
        }

        [Fact]
        public void V52_A3_多表链_Oracle_单目标_OF带别名与列名()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                // Oracle 官方：OF 里的列**只用于指认是哪张表**，取主键列即可。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("d", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"d\".\"Id\"", sql);
            }
        }

        [Fact]
        public void V52_A3_单表链_Oracle_仍裸FOR_UPDATE_不含OF()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                // 单表链不给列名 —— 唯一表时「裸 FOR UPDATE」与「FOR UPDATE OF 该表」等价
                // （Oracle 官方："If your query references a single table then there is no difference"）。
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdateNoWait)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE NOWAIT", sql);
                Assert.DoesNotContain(" OF ", sql);
            }
        }

        [Fact]
        public void V52_A3_多表链_PG_输出不因Oracle需要列名而改变()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // PG 的 OF 只取**表别名** —— Oracle 的"列名"机制对它透明。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("d", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"d\"", sql);
                // ⚠️ 不能断言 DoesNotContain("\"d\".\"Id\"") —— ON 条件里本来就有它（"o"."Id" = "d"."Id"）。
                //    要钉的是「OF 后面**没有**列名」这一点。
                Assert.DoesNotContain("OF \"d\".\"Id\"", sql);
            }
        }

        // ═════════ V52 批次 B：FOR UPDATE × {GROUP BY / HAVING / DISTINCT / 聚合} 构建期拦截 ═════════
        //
        // 判据（4 条，命中任一即抛）：GroupBy 非空 · Having 非空 · Distinct · 投影 lambda 内聚合。
        // ★ **方言相关**：只有 PG / Oracle 明文非法（PG 官方「cannot be used with aggregation」；
        //   Oracle 同一约束报 ORA-02014）⇒ 由 DialectCapabilities.SupportsForUpdateWithGrouping
        //   逐家取真值；SQL Server / MySQL / SQLite 上这些组合**必须照常放行**
        //   —— 守卫过宽本身就是缺陷（V46 的 OrderKeyProjectionGuard 即因判据过宽退役）。
        // ★ **两个落点**：GroupBy / Having / 聚合 在 `Select` 处判；`Distinct` 挂在 `Select` **之后**
        //   （V46 分水岭）⇒ 必须在 `Distinct()` 处判 —— 只在 Select 出口判会漏。
        // ★ **两条构建路径**：单表链 QueryBuilder.SelectCore / 多表链 MultiTableQueryBuilder.Select
        //   （V51 教训：同一判据两条路径各一份实现，只测一条会漏）。
        // ★ 修复前实测（五方言探针）：四种形态在**五家全部渲染成功**，
        //   PG 会产出 `… GROUP BY "o"."Id" FOR UPDATE OF "o"` —— 到库才报错。

        private const string LockGroupingFeature = "FOR UPDATE 挂分组/DISTINCT/聚合";

        [Fact]
        public void V52B_PG_Lock后GroupBy_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .GroupBy(o => new object[] { o.Id })
                        .Select(o => new { o.Id }));

                Assert.Equal(LockGroupingFeature, ex.Feature);
                Assert.Contains("GROUP BY", ex.Message);
            }
        }

        [Fact]
        public void V52B_PG_Lock后GroupBy加Having_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .GroupBy(o => new object[] { o.Id })
                        .Having(o => Sql.Count() > 1)
                        .Select(o => new { Cnt = Sql.Count() }));

                Assert.Equal(LockGroupingFeature, ex.Feature);
                // ★ HAVING 判据**只能与 GROUP BY 同时出现**（本 API 的 Having 挂在 IGroupResult 上），
                //   永远不是"唯一命中项" ⇒ 若只断言 Feature，把 Having 那一块整块摘掉也不会红。
                //   故必须钉住消息里的「HAVING」——这是该判据唯一的可观察形态。
                Assert.Contains("HAVING", ex.Message);
            }
        }

        [Fact]
        public void V52B_PG_Lock后Select再Distinct_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 第二个落点：DISTINCT 是 `Select` 之后才挂的 ⇒ 抛点在 `.Distinct()`。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .Distinct());

                Assert.Equal(LockGroupingFeature, ex.Feature);
                Assert.Contains("DISTINCT", ex.Message);
            }
        }

        [Fact]
        public void V52B_PG_Lock后Select聚合_无GroupBy也抛()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // 无 GROUP BY 的整表聚合同样让「返回行」不再对应基表行（PG 官方口径即"aggregation"）。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { Cnt = Sql.Count() }));

                Assert.Equal(LockGroupingFeature, ex.Feature);
                Assert.Contains("聚合函数", ex.Message);
            }
        }

        [Fact]
        public void V52B_Oracle_Lock后GroupBy_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .GroupBy(o => new object[] { o.Id })
                        .Select(o => new { o.Id }));

                Assert.Equal(LockGroupingFeature, ex.Feature);
            }
        }

        [Fact]
        public void V52B_Oracle_Lock后Select再Distinct_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .Distinct());

                Assert.Equal(LockGroupingFeature, ex.Feature);
            }
        }

        [Fact]
        public void V52B_PG_多表链_Lock后GroupBy_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 多表链走另一条构建路径（MultiTableQueryBuilder.Select），同一判据必须同样生效。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                        .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                        .Lock("d", LockType.ForUpdate)
                        .GroupBy((o, d) => new object[] { o.Id })
                        .Select((o, d) => new { o.Id }));

                Assert.Equal(LockGroupingFeature, ex.Feature);
            }
        }

        // ───────────────────── 反向对照：守卫**不得过宽** ─────────────────────

        [Fact]
        public void V52B_SqlServer_四种形态全部放行()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                // UPDLOCK 是**表级提示**，与分组 / 去重 / 聚合无互斥关系 ⇒ 一条都不该抛。
                string grouped = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .GroupBy(o => new object[] { o.Id })
                    .Select(o => new { o.Id })
                    .ToRendered().Sql;
                Assert.Contains("WITH (UPDLOCK, ROWLOCK)", grouped);
                Assert.Contains("GROUP BY", grouped);

                string distinct = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { o.Id })
                    .Distinct()
                    .ToRendered().Sql;
                Assert.Contains("SELECT DISTINCT", distinct);

                string aggregated = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { Cnt = Sql.Count() })
                    .ToRendered().Sql;
                Assert.Contains("COUNT(*)", aggregated);
            }
        }

        [Fact]
        public void V52B_MySql_GroupBy与Having放行()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                // MySQL 官方 SELECT 页对 FOR UPDATE 的限制只涉及 `OF tbl_name` 的写法，未设分组限制。
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .GroupBy(o => new object[] { o.Id })
                    .Having(o => Sql.Count() > 1)
                    .Select(o => new { Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY `o`.`Id`", sql);
                Assert.Contains("FOR UPDATE OF `o`", sql);
            }
        }

        [Fact]
        public void V52B_Sqlite_GroupBy与Distinct放行()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                // SQLite 本就不渲染 FOR UPDATE（不实现 ILockDialect）⇒ 组合无冲突。
                string distinct = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { o.Id })
                    .Distinct()
                    .ToRendered().Sql;

                Assert.Contains("SELECT DISTINCT", distinct);
                Assert.DoesNotContain("FOR UPDATE", distinct);
            }
        }

        [Fact]
        public void V52B_PG_无分组无去重无聚合_锁照常渲染()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // 对照组：守卫不得把「普通的锁查询」也拦下（过宽 = 缺陷）。
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { o.Id })
                    .ToRendered().Sql;

                Assert.Contains("FOR UPDATE OF \"o\"", sql);
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // V53：锁的**位置**约束 —— 两条互不重叠的轴
        //   ① 集合运算轴：FOR UPDATE 不能与 UNION / INTERSECT / EXCEPT 同处一句
        //      （PG / MySQL / Oracle 三家官方明文禁止；SS 表级提示不受限；SQLite 不渲染）。
        //   ② 非顶层轴：FOR UPDATE 只能出现在**顶层** SELECT 上
        //      （只有 Oracle 官方禁止；PG / MySQL 反而明文允许并阐述了语义）。
        // 两道防线：Expressions/LockScopeGuard（构建期，甲档，四个落点）
        //        + 五家渲染器 RenderForUpdate 的语句嵌套深度判定（渲染期，乙档兜底）。
        // ★ 四个落点：① ProjectionBuilder.Combine（首次成链）· SetOperationBuilder.Combine（追加）
        //             ② CteBody.Combine（CTE 定义体）· SubQueryJoinBuilder 构造（派生表）
        // ★ 乙档兜底**无法从公开 API 直接触发**（甲档总先一步拦下同一批输入）——
        //   它的验证方式是负向验证：摘掉甲档后，目标用例必须仍然抛（但 Feature 换成乙档那条）
        //   ⇒ 见 .probe/neg_p56.py 的第 2 轮。
        // ══════════════════════════════════════════════════════════════════════

        private const string LockSetOperationFeature = "FOR UPDATE 挂集合运算";
        private const string LockSubqueryFeature = "FOR UPDATE 挂非顶层 SELECT";

        // ───────────── ② 同别名重复 Lock 的幂等去重（P0-b⑥）─────────────

        [Fact]
        public void V53_PG_单表链同别名重复Lock_只出一次OF()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // 修复前：ApplyLock 无条件 Add ⇒ `FOR UPDATE OF "o", "o"`（P55 探针实测）。
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Lock("o", LockType.ForUpdate)
                    .ToRendered().Sql;

                Assert.EndsWith("FOR UPDATE OF \"o\"", sql);
                Assert.DoesNotContain("\"o\", \"o\"", sql);
            }
        }

        [Fact]
        public void V53_MySql_批量形态同别名重复Lock_只出一次OF()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                // 批量形态内部逐条走同一个 Lock(别名, 类型) ⇒ 同一份去重判据必须同样生效。
                string sql = db.From<ApplyOrder>("o")
                    .Lock(
                        new LockSpec("o", LockType.ForUpdate),
                        new LockSpec("o", LockType.ForUpdate))
                    .ToRendered().Sql;

                Assert.EndsWith("FOR UPDATE OF `o`", sql);
                Assert.DoesNotContain("`o`, `o`", sql);
            }
        }

        [Fact]
        public void V53_PG_多表链同别名重复Lock_仍然只出一次OF()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // 对照组（对称性）：多表链 V52 起本就去重 ⇒ 本次改动**不得**改变它的行为。
                // 两条链问同一个问题，是这个修复的全部意义。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("d", LockType.ForUpdate)
                    .Lock("d", LockType.ForUpdate)
                    .Select((o, d) => new { o.Id })
                    .ToRendered().Sql;

                Assert.EndsWith("FOR UPDATE OF \"d\"", sql);
                Assert.DoesNotContain("\"d\", \"d\"", sql);
            }
        }

        [Fact]
        public void V53_PG_两个不同别名各锁一次_两个目标都在()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 去重的边界：只去**同别名**，不同别名必须各自保留
                //   （去重写成"只留一个目标"就变成丢锁了 —— 那是更严重的缺陷）。
                string sql = db.From<ApplyOrder, ApplyOrderDetail>("o", "d")
                    .InnerJoin<ApplyOrder, ApplyOrderDetail>((o, d) => o.Id == d.Id)
                    .Lock("o", LockType.ForUpdate)
                    .Lock("d", LockType.ForUpdate)
                    .Select((o, d) => new { o.Id })
                    .ToRendered().Sql;

                Assert.EndsWith("FOR UPDATE OF \"o\", \"d\"", sql);
            }
        }

        // ───────────── ① 集合运算轴：构建期否决（甲档）─────────────

        [Fact]
        public void V53_PG_左操作数带锁_Union抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id })));

                Assert.Equal(LockSetOperationFeature, ex.Feature);
                // 锁目标要进消息 —— 否则用户不知道是哪一次 Lock 踩的线。
                Assert.Contains("本次涉及的锁目标：o", ex.Message);
            }
        }

        [Fact]
        public void V53_PG_右操作数带锁_同样抛()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 判据必须**两侧都查**：只查左操作数会放过"锁在右边"这一半。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Select(o => new { o.Id })
                        .Union(db.From<ApplyOrder>("o2")
                            .Lock("o2", LockType.ForUpdate)
                            .Select(o2 => new { o2.Id })));

                Assert.Equal(LockSetOperationFeature, ex.Feature);
                Assert.Contains("本次涉及的锁目标：o2", ex.Message);
            }
        }

        [Fact]
        public void V53_PG_两侧都带锁_消息里两个目标都在()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .Union(db.From<ApplyOrder>("o2")
                            .Lock("o2", LockType.ForUpdate)
                            .Select(o2 => new { o2.Id })));

                Assert.Equal(LockSetOperationFeature, ex.Feature);
                Assert.Contains("o、o2", ex.Message);
            }
        }

        [Fact]
        public void V53_Oracle_左操作数带锁_Union抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                {
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id }))
                        // ★ 渲染也放进 lambda：甲档被摘掉时，乙档会以「（渲染期兜底）」
                        //   那条 Feature 显形 —— 负向验证据此区分两道防线。
                        .ToRendered();
                });

                // ★ Feature 必须精确指向**集合运算**这条 —— Oracle 上非顶层轴同样是 false，
                //   若两条判据的 Feature 混成一个，就分不出是哪条防线报的（详见乙档的负向验证）。
                Assert.Equal(LockSetOperationFeature, ex.Feature);
            }
        }

        [Fact]
        public void V53_MySql_左操作数带锁_UnionAll抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                    db.From<ApplyOrder>("o")
                        .Lock("o", LockType.ForUpdate)
                        .Select(o => new { o.Id })
                        .UnionAll(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id })));

                Assert.Equal(LockSetOperationFeature, ex.Feature);
            }
        }

        // ────────── ① 反向对照：允许该组合的方言必须放行 ──────────

        [Fact]
        public void V53_SqlServer_带锁Union放行()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                // UPDLOCK 是**表级提示**，与集合运算无互斥关系 ⇒ 一条都不该抛。
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { o.Id })
                    .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id }))
                    .ToRendered().Sql;

                Assert.Contains("WITH (UPDLOCK, ROWLOCK)", sql);
                Assert.Contains("UNION", sql);
            }
        }

        [Fact]
        public void V53_Sqlite_带锁Union放行且不渲染锁()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                string sql = db.From<ApplyOrder>("o")
                    .Lock("o", LockType.ForUpdate)
                    .Select(o => new { o.Id })
                    .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id }))
                    .ToRendered().Sql;

                Assert.Contains("UNION", sql);
                Assert.DoesNotContain("FOR UPDATE", sql);
            }
        }

        [Fact]
        public void V53_PG_无锁Union放行()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // 对照组：守卫只能拦「带锁」的那一支，不得把普通集合运算也拦下。
                string sql = db.From<ApplyOrder>("o")
                    .Select(o => new { o.Id })
                    .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id }))
                    .ToRendered().Sql;

                Assert.Contains("UNION", sql);
                Assert.DoesNotContain("FOR UPDATE", sql);
            }
        }

        [Fact]
        public void V53_PG_无锁三段集合运算放行()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                // ★ 追加路径（SetOperationBuilder.Combine）的对照组：左右都无锁 ⇒ 照常成链。
                string sql = db.From<ApplyOrder>("o")
                    .Select(o => new { o.Id })
                    .Union(db.From<ApplyOrder>("o2").Select(o2 => new { o2.Id }))
                    .UnionAll(db.From<ApplyOrder>("o3").Select(o3 => new { o3.Id })
                        .Union(db.From<ApplyOrder>("o4").Select(o4 => new { o4.Id })))
                    .ToRendered().Sql;

                Assert.Contains("UNION ALL", sql);
            }
        }

        // ───────────── ② 非顶层轴：构建期否决（甲档）─────────────

        [Fact]
        public void V53_Oracle_CTE定义体带锁_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom");

                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                {
                    ctes["bom"].Body = db.From<CteMaterial>("m")
                        .Lock("m", LockType.ForUpdate)
                        .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                        {
                            Id = m.Id,
                            Path = m.Name,
                            Level = 1
                        });

                    // ★ 渲染也放进同一个 lambda：甲档（构建期）本该在上一行就拦下；
                    //   万一甲档被摘掉，乙档（渲染期深度兜底）会在这里以**另一个 Feature**
                    //   报出来 —— 这正是负向验证能区分两道防线的依据。
                    db.From<CteBomRow>(ctes["bom", "b"])
                        .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                        {
                            Id = b.Id,
                            Path = b.Path,
                            Level = b.Level
                        })
                        .ToRendered();
                });

                Assert.Equal(LockSubqueryFeature, ex.Feature);
                // 落点要进消息 —— CTE 可以有多个体，得说清是第几个。
                Assert.Contains("CTE \"bom\" 的定义体", ex.Message);
            }
        }

        [Fact]
        public void V53_Oracle_LeftJoinSub内层带锁_抛NotSupportedException()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                var sub = db.From<ApplyOrderDetail>("d")
                    .Lock("d", LockType.ForUpdate)
                    .Select(x => new { x.Id, x.Amount });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(() =>
                {
                    db.From<ApplyOrder>("o")
                        .LeftJoinSub(sub, "s", (o, s) => o.Id == s.Id)
                        .Select((o, s) => new { o.Id, s.Amount })
                        // ★ 同上：渲染也放进 lambda，让乙档在甲档被摘掉时有机会显形。
                        .ToRendered();
                });

                Assert.Equal(LockSubqueryFeature, ex.Feature);
                Assert.Contains("LeftJoinSub", ex.Message);
            }
        }

        // ────────── ② 反向对照：PG / MySQL 官方**允许**，必须放行 ──────────

        [Fact]
        public void V53_PG_CTE定义体带锁_放行且锁在CTE内()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom");
                ctes["bom"].Body = db.From<CteMaterial>("m")
                    .Lock("m", LockType.ForUpdate)
                    .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                    {
                        Id = m.Id,
                        Path = m.Name,
                        Level = 1
                    });

                string sql = db.From<CteBomRow>(ctes["bom", "b"])
                    .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                    {
                        Id = b.Id,
                        Path = b.Path,
                        Level = b.Level
                    })
                    .ToRendered().Sql;

                // ★ PG 官方**推荐**的形状：「these clauses do not apply to WITH queries referenced
                //   by the primary query. If you want row locking to occur within a WITH query,
                //   specify a locking clause within the WITH query.」
                //   ⇒ 锁留在 CTE 体内、**不**外溢，正是本库 V49 WithSubQuery 渲染的形状。
                Assert.Contains("FOR UPDATE OF \"m\")", sql);
            }
        }

        [Fact]
        public void V53_PG_LeftJoinSub内层带锁_放行且锁在派生表内()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                var sub = db.From<ApplyOrderDetail>("d")
                    .Lock("d", LockType.ForUpdate)
                    .Select(x => new { x.Id, x.Amount });

                string sql = db.From<ApplyOrder>("o")
                    .LeftJoinSub(sub, "s", (o, s) => o.Id == s.Id)
                    .Select((o, s) => new { o.Id, s.Amount })
                    .ToRendered().Sql;

                // PG 官方：「When a locking clause appears in a sub-SELECT, the rows locked are
                // those returned to the outer query by the sub-query.」⇒ 合法且有明确语义。
                Assert.Contains("FOR UPDATE OF \"d\") AS \"s\"", sql);
            }
        }

        [Fact]
        public void V53_SqlServer_两条轴全部放行()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                // 表级提示不受任何一条"位置"约束 ⇒ 两种形态都必须照常渲染（守卫不得过宽）。
                CteSet<CteBomRow> ctes = db.Ctes<CteBomRow>("bom");
                ctes["bom"].Body = db.From<CteMaterial>("m")
                    .Lock("m", LockType.ForUpdate)
                    .Select<CteMaterial, CteBomRow>(m => new CteBomRow
                    {
                        Id = m.Id,
                        Path = m.Name,
                        Level = 1
                    });

                string sql = db.From<CteBomRow>(ctes["bom", "b"])
                    .Select<CteBomRow, CteBomRow>(b => new CteBomRow
                    {
                        Id = b.Id,
                        Path = b.Path,
                        Level = b.Level
                    })
                    .ToRendered().Sql;

                // 锁以表级提示落在 CTE 定义体内部的 FROM 上。
                Assert.Contains("WITH (UPDLOCK, ROWLOCK)", sql);
            }
        }
    }
}
