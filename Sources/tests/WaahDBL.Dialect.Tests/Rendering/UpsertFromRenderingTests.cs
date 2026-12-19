using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Rendering
{
    /// <summary>
    /// <c>Upsert.From(查询)</c> 的五方言渲染（V92）。
    /// <para>
    /// <b>这条测试守的是什么</b>：源列名与目标列名<b>不是同一个名字</b> ——
    /// <c>Insert</c> 用物理列名 <c>lot_no</c>，而 <c>Select</c> 到实体的别名是属性名 <c>LotNo</c>。
    /// 两者若混用，SQL 会在跑起来之后才报「无效列」，而那时已经无法从生成的 SQL 看出问题根源。
    /// 所以这里对五种形态分别钉住：**源引用必须是属性名**、**INSERT 列必须是物理名**。
    /// </para>
    /// <para>
    /// <b>为什么不在真库测</b>：真库那条验证「行为对不对」（插了/更新了），
    /// 这条验证「拼出来的 SQL 形态对不对」——两者失败时的定位成本差一个数量级。
    /// </para>
    /// </summary>
    public class UpsertFromRenderingTests
    {
        public static IEnumerable<object[]> AllDialects()
        {
            yield return new object[] { new SqlServerDialect() };
            yield return new object[] { new PostgreSqlDialect() };
            yield return new object[] { new MySqlDialect() };
            yield return new object[] { new OracleDialect() };
            yield return new object[] { new SqliteDialect() };
        }

        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static IProjection<TinyProbe> BuildSource(WaahDBLContext db)
        {
            return db.From<TinyProbe>()
                .Where(p => p.Id > 0)
                .Select(p => new TinyProbe { Id = p.Id, LotNo = p.LotNo });
        }

        /// <summary>
        /// <b>源引用用属性名、INSERT 列用物理名</b>——这是 V92 最容易写反的一处。
        /// </summary>
        [Theory]
        [MemberData(nameof(AllDialects))]
        public void UpsertFrom_源列名用属性名_插入列用物理名(IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                RenderedSql rendered = db.Upsert<TinyProbe>()
                    .From(BuildSource(db))
                    .WhenMatched((existing, incoming) => new TinyProbe { LotNo = incoming.LotNo })
                    .ToRendered();

                // 源查询被内联（派生表）。
                Assert.Contains("SELECT", rendered.Sql);

                // 源列名以属性名形式出现（`lot_no AS "LotNo"` 与后续引用）。
                Assert.Contains("LotNo", rendered.Sql);

                // INSERT 一侧仍是物理列名。
                Assert.Contains("lot_no", rendered.Sql);

                // ★ 正确性（源引用到底用了哪个名字）交给真库用例 —— 字符串断言在此处
                //   无法区分「EXCLUDED.lot_no」（PG/SQLite 的正确形态）与「source.lot_no」（错误形态），
                //   硬写会让测试变成方言分支的复制品。参见 UpsertFromRealDbTests。
            }
        }

        /// <summary>
        /// <b>五方言都要走到「从 SELECT 取数」的形态</b>，而不是退化成空 VALUES。
        /// </summary>
        [Theory]
        [MemberData(nameof(AllDialects))]
        public void UpsertFrom_不渲染空VALUES(IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                RenderedSql rendered = db.Upsert<TinyProbe>()
                    .From(BuildSource(db))
                    .WhenMatched((existing, incoming) => new TinyProbe { LotNo = incoming.LotNo })
                    .ToRendered();

                Assert.DoesNotContain("VALUES  ON", rendered.Sql);
                Assert.DoesNotContain("VALUES  ;", rendered.Sql);
            }
        }

        /// <summary>
        /// <b>From 与 Values 互斥</b>：两者都设置时构建期抛，报错要点名"二选一"。
        /// </summary>
        [Fact]
        public void UpsertFrom_与Values互斥()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                UpsertBuilder<TinyProbe> builder = db.Upsert<TinyProbe>()
                    .Values(new TinyProbe { Id = 1, LotNo = "a" });

                Assert.Throws<InvalidOperationException>(
                    delegate { builder.From(BuildSource(db)); });
            }
        }

        /// <summary>
        /// <b>反方向的互斥也要拦</b>：先 <c>.From(q)</c> 再 <c>.Values(e)</c>。
        /// <para>
        /// 只拦一个方向比完全不拦更危险 —— 用户从「Values 后 From」收到过报错，
        /// 会自然以为反方向也安全，而那个实体会被<b>静默丢弃</b>（执行时 From 优先）。
        /// </para>
        /// </summary>
        [Fact]
        public void UpsertFrom_先From后Values_也要抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                UpsertBuilder<TinyProbe> builder = db.Upsert<TinyProbe>().From(BuildSource(db));

                Assert.Throws<InvalidOperationException>(
                    delegate { builder.Values(new TinyProbe { Id = 1, LotNo = "a" }); });

                Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        builder.Values(new List<TinyProbe>
                        {
                            new TinyProbe { Id = 2, LotNo = "b" }
                        });
                    });
            }
        }

        /// <summary>
        /// <b>From 与 UseTempDB 互斥</b>：临时表通道是为内存实体设计的，From 的源本身就是查询。
        /// <para>
        /// 两者同时设置时，执行分支里 From 排在前面，UseTempDB 会被<b>静默吃掉</b> ——
        /// 结果虽然还对，但用户显式给的配置失效了，这正是「绝不静默降级」禁止的形态。
        /// </para>
        /// </summary>
        [Fact]
        public void UpsertFrom_与UseTempDB互斥()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.Upsert<TinyProbe>()
                            .From(BuildSource(db))
                            .Config(c => c.UseTempDB = true)
                            .ToRendered();
                    });

                Assert.Contains("UseTempDB", error.Message);
            }
        }

        /// <summary>
        /// <b>源缺列时构建期抛</b>，报文要列出缺了哪个（而不是等数据库报「无效列」）。
        /// </summary>
        [Fact]
        public void UpsertFrom_源缺列_构建期抛()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                // 只 Select 一列 —— TinyProbe 还有 LotNo 要写。
                IProjection<TinyProbe> partial = db.From<TinyProbe>()
                    .Select(p => new TinyProbe { Id = p.Id });

                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate
                    {
                        db.Upsert<TinyProbe>().From(partial).ToRendered();
                    });

                Assert.Contains("LotNo", error.Message);
            }
        }
    }
}
