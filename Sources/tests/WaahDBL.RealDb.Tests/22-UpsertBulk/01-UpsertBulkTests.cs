using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace WaahDBL.RealDb.Tests.UpsertBulk
{
    /// <summary>
    /// <b>批量 Upsert 的驱动级通道（L3）</b> —— 从「仅 SQL Server」扩到四家。
    /// <para>
    /// <b>补齐前</b>：<c>IUpsertBulkDialect</c> 只有 SQL Server 实现，
    /// PG / MySQL / Oracle 的批量 Upsert 只能走 L2（多行 VALUES 拼成一条
    /// <c>ON CONFLICT</c> / <c>ON DUPLICATE KEY</c> / <c>MERGE</c>）。
    /// 与 RepoDb 的 BulkMerge（四库都有驱动级通道）相比，这是唯一的<b>数量级</b>差距。
    /// </para>
    /// <para>
    /// <b>补齐后</b>：四家共用一个核心编排（建 staging → 驱动灌数 → 单条 UPSERT → 删 staging），
    /// provider 只实现「灌数 + 建/删表 DDL」，落库语句由各自的 <c>RenderUpsert</c> 渲染。
    /// </para>
    /// <para>
    /// <b>四家的落库语句（均已实测通过）</b>：
    /// <list type="bullet">
    /// <item>SS：<c>MERGE INTO t dst USING #stage src ON … WHEN MATCHED/NOT MATCHED</c></item>
    /// <item>PG：<c>INSERT INTO t (cols) SELECT src.cols FROM stage AS src ON CONFLICT (keys) DO UPDATE SET c = EXCLUDED.c</c></item>
    /// <item>MySQL：<c>INSERT INTO t (cols) SELECT src.cols FROM stage AS src ON DUPLICATE KEY UPDATE c = src.c</c></item>
    /// <item>Oracle：<c>MERGE INTO t dst USING stage src ON … WHEN MATCHED/NOT MATCHED</c></item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>不照抄 RepoDb 的 MySQL 两段式</b>（<c>UPDATE JOIN</c> + <c>INSERT anti-join</c>）：
    /// MySQL 支持单条 <c>INSERT … SELECT … ON DUPLICATE KEY UPDATE</c>，一次往返、天然原子。
    /// RepoDb 用两段大概率是为了它的 <c>identityBehavior</c>（把 identity 预分配回实体），
    /// 我们走 <c>OUTPUT</c>/<c>RETURNING</c> 独立通道，没有这个包袱。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertBulkTests
    {
        private readonly ITestOutputHelper _output;

        public UpsertBulkTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static void WithTree(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbTreeScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>一批「1 行已存在 + 1 行新增」的数据：id=1 改、id=99 插。</summary>
        private static List<BomTable> Rows()
        {
            return new List<BomTable>
            {
                new BomTable { Id = 1, ParentId = null, Name = "rootX", Qty = 111 },
                new BomTable { Id = 99, ParentId = 1, Name = "new99", Qty = 999 }
            };
        }

        /// <summary>
        /// <b>四库真跑</b>：<c>UseTempDB = true</c> 走 L3，验证「更新已有行 + 插入新行」都对。
        /// <para>
        /// 用 <c>smoke_bom</c>（主键 <c>id</c> 非自增）—— 灌数清单包含主键，
        /// 能顺带验证「staging 建表用的是显式列定义而非 <c>LIKE target</c>」
        /// （后者会复制 NOT NULL/主键约束，与灌数清单不一致时直接失败）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量Upsert_驱动通道_四库真跑(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 既无临时表也无驱动级灌数 → 构建期抛（能力缺口，明确报错而非静默降级）。
                WithTree(engine, db =>
                {
                    Assert.Throws<WaahDBL.NotSupportedException>(() =>
                        db.Upsert<BomTable>().Values(Rows()).Config(c => c.UseTempDB = true).Execute());
                });
                return;
            }

            WithTree(engine, db =>
            {
                UpsertResult result = db.Upsert<BomTable>()
                    .Values(Rows())
                    .Config(c => c.UseTempDB = true)
                    .Execute();

                Assert.True(result.AffectedRows > 0, "应有行被影响");

                // 新行插入成功。
                Assert.Equal(1L, db.From<BomTable>().Where(x => x.Id == 99).Count());

                // 已有行被更新。
                BomTable updated = db.From<BomTable>().Where(x => x.Id == 1).ToList()[0];
                Assert.Equal("rootX", updated.Name);
                Assert.Equal(111, updated.Qty);

                // 总行数 = 种子 7 + 新增 1。
                Assert.Equal(8L, db.From<BomTable>().Count());
            });
        }

        /// <summary>
        /// <b><c>DoNothing()</c> 必须穿过临时表通道</b>（V89 B0 修的静默 bug）。
        /// <para>
        /// 临时表路径此前用 7 参构造 <c>(…, skipUnchanged, FromNode sourceTable)</c>，
        /// 该重载把 <c>doNothing</c> 默认成 <c>false</c> ⇒ 渲染器仍写
        /// <c>WHEN MATCHED THEN UPDATE SET</c>，而赋值清单在 DoNothing 下是<b>空列表</b>，
        /// 于是产出「空 SET」的非法 SQL（SS/Oracle 语法错、MySQL 悬空 ODKU）。
        /// </para>
        /// <para>
        /// 断言口径：已存在的 <c>id=1</c> 必须**原样不动**（种子是 root/1，本批想写 rootX/111），
        /// 新行 <c>id=99</c> 照常插入。只看「没抛异常」是不够的 —— 错写成 UPDATE 时也不会抛。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量Upsert_DoNothing_临时表通道_四库真跑(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 没有临时表通道；UseTempDB 的构建期否决已由上一个用例覆盖。
                return;
            }

            WithTree(engine, db =>
            {
                db.Upsert<BomTable>()
                    .Values(Rows())
                    .DoNothing()
                    .Config(c => c.UseTempDB = true)
                    .Execute();

                // 已存在的行必须保持种子值（DoNothing = 冲突时不碰它）。
                BomTable kept = db.From<BomTable>().Where(x => x.Id == 1).ToList()[0];
                Assert.Equal("root", kept.Name);
                Assert.Equal(1, kept.Qty);

                // 不冲突的新行照常插入。
                Assert.Equal(1L, db.From<BomTable>().Where(x => x.Id == 99).Count());
                Assert.Equal(8L, db.From<BomTable>().Count());
            });
        }

        /// <summary>
        /// <b>降级保护</b>：Oracle 的 staging DDL 会隐式提交，所以「已有外层事务时」必须回退 L2，
        /// 否则外层事务的原子性会被静默破坏。
        /// <para>
        /// 断言方式：在外层事务里调 UseTempDB 批量 upsert，然后 <b>Rollback</b> ——
        /// 若真的回退到了 L2，回滚后数据应<b>不存在</b>；若错误地走了 L3，DDL 已提交，数据会残留。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void 批量Upsert_Oracle有外层事务_回退L2保住原子性()
        {
            WithTree(DbEngine.Oracle, db =>
            {
                long before = db.From<BomTable>().Count();

                using (Execution.WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.Upsert<BomTable>()
                        .Values(Rows())
                        .Config(c => c.UseTempDB = true)
                        .Execute();

                    tx.Rollback();
                }

                // 回滚后必须回到原状 —— 残留 = 走到了会被 DDL 隐式提交的 L3。
                Assert.Equal(before, db.From<BomTable>().Count());
                Assert.Equal(0L, db.From<BomTable>().Where(x => x.Id == 99).Count());
            });
        }

        /// <summary>
        /// <b>渲染形态</b>：四家的落库语句各长什么样（不连库）。
        /// <para>
        /// 这条守的是「staging 表被当作 SELECT 源 / USING 源」这个关键结构 ——
        /// 若哪天有人把 <c>SourceTable</c> 分支删了，L2 形态会回来（<c>VALUES</c>），
        /// 而 L3 传进来的 <c>Rows</c> 是空的 ⇒ 渲染出 <c>VALUES </c> 后直接断句，一眼可见。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "MERGE INTO", "USING")]
        [InlineData("PostgreSql", "INSERT INTO", "ON CONFLICT")]
        [InlineData("MySql", "INSERT INTO", "ON DUPLICATE KEY UPDATE")]
        [InlineData("Oracle", "MERGE INTO", "USING")]
        public void 渲染_四家L3形态(string dialectName, string head, string tail)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                string sql = db.Upsert<BomTable>()
                    .Values(Rows())
                    .Config(c => c.UseTempDB = true)
                    .ToRendered().Sql;

                _output.WriteLine("[" + dialectName + "] " + sql);

                Assert.Contains(head, sql);
                Assert.Contains(tail, sql);

                // L3 必须引用 staging 表（这是它与 L2 的根本区别）。
                Assert.Contains("staging_", sql);
            }
        }

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static WaahDBL.Dialect.IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new WaahDBL.Providers.SqlServer.SqlServerDialect();
                case "PostgreSql": return new WaahDBL.Providers.PostgreSql.PostgreSqlDialect();
                case "MySql": return new WaahDBL.Providers.MySql.MySqlDialect();
                case "Oracle": return new WaahDBL.Providers.Oracle.OracleDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }
    }
}
