using System;
using System.Collections.Generic;
using System.Data;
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
    /// <c>ToRendered()</c> / <c>ToRenderedPretty()</c> 的契约测试。
    /// <para>
    /// 核心命题一句话：<b>两条出口消费同一份 <see cref="RenderedSql"/>，<c>Sql</c> 必须逐字符相同，
    /// 差别只在 <c>Parameters</c> 交不交出来</b>——所以这里的主断言一律是"对照"，
    /// 而不是另抄一份硬编码 SQL（抄一份就成了两份真相，正是本设计要防的事）。
    /// </para>
    /// <para>
    /// 五方言各自跑一遍，因为参数前缀（<c>@</c> / <c>:</c>）是方言决定的，
    /// 直接决定 <c>ParameterSpec.Name</c> 的值。
    /// </para>
    /// </summary>
    public class RenderedParameterTests
    {
        // ───────────────────────── 五方言上下文 ─────────────────────────

        public static IEnumerable<object[]> AllDialects()
        {
            yield return new object[] { new SqlServerDialect() };
            yield return new object[] { new PostgreSqlDialect() };
            yield return new object[] { new MySqlDialect() };
            yield return new object[] { new OracleDialect() };
            yield return new object[] { new SqliteDialect() };
        }

        private static WaahDBLContext Create(IDialect dialect, SqlFormatOptions format = null)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.Format = format;
            return new WaahDBLContext(options);
        }

        // ───────────────── ① 唯一渲染出口必须一次交齐文本与参数 ─────────────────

        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 渲染出口_文本与参数来自同一次渲染(IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001")
                    .Select(t => new { t.Id, t.LotNo })
                    .ToRendered();

                // P31：ToSql / ToPrettySql 已退役，理由正是「文本只是产物的一半」。
                // 本用例钉住唯一出口必须一次交齐两半 —— 参数清单里有，文本里也有它的占位符。
                Assert.Single(rendered.Parameters);
                Assert.Equal("L001", rendered.Parameters[0].Value);
                Assert.Contains(rendered.Parameters[0].Name, rendered.Sql);
            }
        }

        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 美化出口_文本与参数来自同一次渲染(IDialect dialect)
        {
            SqlFormatOptions format = new SqlFormatOptions();
            format.Enabled = true;

            using (WaahDBLContext db = Create(dialect, format))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001")
                    .Select(t => new { t.Id, t.LotNo })
                    .ToRenderedPretty();

                // 美化只重排文本，参数清单照旧随之交出（唯一出口的另一半）。
                Assert.Single(rendered.Parameters);
                Assert.Equal("L001", rendered.Parameters[0].Value);
                Assert.Contains(rendered.Parameters[0].Name, rendered.Sql);
            }
        }

        // ──────────── ①-b 跨两次渲染：之前交出的参数表不得被就地覆盖（P13 / Bug3）────────────

        /// <summary>
        /// P13 / Bug3 回归（<b>五方言同锁</b>）：渲染器实例在 Context 上<b>被缓存复用</b>，而
        /// <c>RenderedSql.Parameters</c> 是<b>公开</b>属性。修复前 <c>Render()</c> 走
        /// <c>_parameters.Clear()</c> 复用<b>同一个 List 实例</b> ⇒ 同一 Context 内第二次渲染会
        /// <b>就地清空并重填</b>第一次已经交出去的参数表 —— 即「静默错参数」。
        /// <para>
        /// 与 ① 的区别：① 只渲染<b>一次</b>，碰不到实例复用，因此抓不住本缺陷。本条必须
        /// <b>渲染两次并持有第一次的 <see cref="RenderedSql"/></b>。第二次刻意让参数<b>个数不同</b>
        /// （1 → 2），把「就地覆盖」的两种破绽（值变 / 长度变）一并封死。
        /// </para>
        /// <para>
        /// 为什么此前没露出来：库内执行路径都是「渲染一次 → 立刻消费参数建 <c>DbParameter</c>」，
        /// 中间没有第二次渲染。但只要有人把 <c>RenderedSql</c> 存起来（<c>ToRendered()</c> 正是为此存在），
        /// 参数就会被换掉。
        /// </para>
        /// </summary>
        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 连续两次渲染_先交出的参数表不被篡改(IDialect dialect)
        {
            using (WaahDBLContext db = Create(dialect))
            {
                RenderedSql first = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "FIRST")
                    .Select(t => new { t.Id })
                    .ToRendered();

                // 第二次参数个数不同（1 → 2）：修复前 first 与 second 是同一个 List，
                // second 渲染完 first 会同时丢掉值与长度两样东西。
                RenderedSql second = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "SECOND" && t.Id > 5)
                    .Select(t => new { t.Id })
                    .ToRendered();

                Assert.Single(first.Parameters);
                Assert.Equal("FIRST", first.Parameters[0].Value);
                Assert.Equal(2, second.Parameters.Count);
                Assert.Equal("SECOND", second.Parameters[0].Value);
            }
        }

        // ───────────────────── ② 美化只重排 SQL，不动参数 ─────────────────────

        [Theory]
        [MemberData(nameof(AllDialects))]
        public void 美化不改变参数清单(IDialect dialect)
        {
            SqlFormatOptions format = new SqlFormatOptions();
            format.Enabled = true;

            using (WaahDBLContext db = Create(dialect, format))
            {
                RenderedSql plain = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001" && t.Id > 5)
                    .Select(t => new { t.Id, t.LotNo })
                    .ToRendered();

                RenderedSql pretty = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001" && t.Id > 5)
                    .Select(t => new { t.Id, t.LotNo })
                    .ToRenderedPretty();

                Assert.Equal(plain.Parameters.Count, pretty.Parameters.Count);

                for (int i = 0; i < plain.Parameters.Count; i++)
                {
                    Assert.Equal(plain.Parameters[i].Name, pretty.Parameters[i].Name);
                    Assert.Equal(plain.Parameters[i].Value, pretty.Parameters[i].Value);
                    Assert.Equal(plain.Parameters[i].DbType, pretty.Parameters[i].DbType);
                }
            }
        }

        // ───────────────────── ③ 参数名 / 值 / 类型三件套 ─────────────────────

        [Fact]
        public void SqlServer_参数名带at前缀_值可读_类型来自列元数据()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001" && t.Id > 5)
                    .Select(t => new { t.Id })
                    .ToRendered();

                Assert.Equal(2, rendered.Parameters.Count);

                ParameterSpec lotNo = rendered.Parameters[0];
                Assert.Equal("@p0", lotNo.Name);          // 方言前缀由 IDialect 决定
                Assert.Equal("L001", lotNo.Value);
                Assert.Equal(DbType.String, lotNo.DbType); // 来自 [Column(Name="lot_no", Length=50)]
                Assert.Equal(50, lotNo.Size);

                ParameterSpec id = rendered.Parameters[1];
                Assert.Equal("@p1", id.Name);
                Assert.Equal(5, id.Value);
                Assert.Equal(DbType.Int32, id.DbType);
            }
        }

        [Fact]
        public void Oracle_参数名带冒号前缀()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(t => t.LotNo == "L001")
                    .Select(t => new { t.Id })
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(":p0", rendered.Parameters[0].Name);
                Assert.Equal("L001", rendered.Parameters[0].Value);
            }
        }

        [Fact]
        public void 列表参数_逐项展开且序号连续()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(t => t.Id == 1 || t.Id == 2 || t.Id == 3)
                    .Select(t => new { t.Id })
                    .ToRendered();

                Assert.Equal(3, rendered.Parameters.Count);
                Assert.Equal("@p0", rendered.Parameters[0].Name);
                Assert.Equal("@p1", rendered.Parameters[1].Name);
                Assert.Equal("@p2", rendered.Parameters[2].Name);
                Assert.Equal(1, rendered.Parameters[0].Value);
                Assert.Equal(2, rendered.Parameters[1].Value);
                Assert.Equal(3, rendered.Parameters[2].Value);
            }
        }

        [Fact]
        public void 无参数查询_参数清单为空集合而非null()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.From<TinyProbe>("t").ToRendered();

                Assert.NotNull(rendered.Parameters);
                Assert.Empty(rendered.Parameters);
            }
        }

        // ───────────────────── ④ 四条查询链统一出口 ─────────────────────

        [Fact]
        public void 投影链_接口上即可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                // 变量声明为接口类型——验证方法确实在 ITerminal<T> 上，
                // 而不是靠具体类"碰巧也有"。链式中途返回接口类型时不能丢。
                ITerminal<TinyProbe> chain = db.From<TinyProbe>("t").Where(t => t.Id > 0);

                RenderedSql rendered = chain.ToRendered();

                Assert.Equal(chain.ToRendered().Sql, rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal(0, rendered.Parameters[0].Value);
            }
        }

        [Fact]
        public void 多表链_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .Where((o, d) => o.Status == "Paid")
                    .ToRendered();

                Assert.False(string.IsNullOrEmpty(rendered.Sql));
                Assert.True(rendered.Parameters.Count >= 1);
                Assert.Equal("Paid", rendered.Parameters[0].Value);
                Assert.Equal(DbType.String, rendered.Parameters[0].DbType);
            }
        }

        [Fact]
        public void 集合运算链_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.From<TinyProbe>("a")
                    .Where(t => t.LotNo == "L001")
                    .Select(t => new { t.Id, t.LotNo })
                    .Union(db.From<TinyProbe>("b")
                        .Where(t => t.LotNo == "L002")
                        .Select(t => new { t.Id, t.LotNo }))
                    .ToRendered();

                Assert.Contains("UNION", rendered.Sql);
                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal("L001", rendered.Parameters[0].Value);
                Assert.Equal("L002", rendered.Parameters[1].Value);
            }
        }

        // ───────────────────── ⑤ DML 侧出口 ─────────────────────

        [Fact]
        public void Insert_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string plain = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L009" })
                    .ToRendered().Sql;

                RenderedSql rendered = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L009" })
                    .ToRendered();

                Assert.Equal(plain, rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal("L009", rendered.Parameters[0].Value);
                Assert.Equal(DbType.String, rendered.Parameters[0].DbType);
            }
        }

        [Fact]
        public void Update_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string plain = db.Update<TinyProbe>()
                    .Set(t => t.LotNo, "L010")
                    .Where(t => t.Id == 7)
                    .ToRendered().Sql;

                RenderedSql rendered = db.Update<TinyProbe>()
                    .Set(t => t.LotNo, "L010")
                    .Where(t => t.Id == 7)
                    .ToRendered();

                Assert.Equal(plain, rendered.Sql);
                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal("L010", rendered.Parameters[0].Value);
                Assert.Equal(7, rendered.Parameters[1].Value);
            }
        }

        [Fact]
        public void Delete_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.Delete<TinyProbe>()
                    .Where(t => t.Id == 7)
                    .ToRendered();

                Assert.Contains("DELETE", rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal(7, rendered.Parameters[0].Value);
            }
        }

        [Fact]
        public void OutputQuery_可调ToRendered()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                string plain = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L011" })
                    .Output<int>(i => i.Id)
                    .ToRendered().Sql;

                RenderedSql rendered = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new TinyProbe { LotNo = "L011" })
                    .Output<int>(i => i.Id)
                    .ToRendered();

                Assert.Equal(plain, rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal("L011", rendered.Parameters[0].Value);
            }
        }

        // ───────────────────── ⑥ 空集语义：不返回 null ─────────────────────

        [Fact]
        public void InsertInto_空集_空SQL加空参数集合()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.InsertInto<TinyProbe>()
                    .Columns(t => new { t.LotNo })
                    .Values(new List<TinyProbe>())
                    .ToRendered();

                Assert.Equal(string.Empty, rendered.Sql);
                Assert.NotNull(rendered.Parameters);
                Assert.Empty(rendered.Parameters);

                // 调用方遍历不应 NRE —— 这正是返回空集合而非 null 的理由。
                int n = 0;
                foreach (ParameterSpec p in rendered.Parameters)
                {
                    n++;
                }

                Assert.Equal(0, n);
            }
        }

        [Fact]
        public void Delete_实体直传_空集_空SQL加空参数集合()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.Delete<TinyProbe>()
                    .Values(new List<TinyProbe>())
                    .ToRendered();

                Assert.Equal(string.Empty, rendered.Sql);
                Assert.NotNull(rendered.Parameters);
                Assert.Empty(rendered.Parameters);
            }
        }

        [Fact]
        public void Delete_实体直传_按主键定位_渲染带参数()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                RenderedSql rendered = db.Delete<TinyProbe>()
                    .Values(new TinyProbe { Id = 7 })
                    .ToRendered();

                // 单行实体直传：WHERE 主键 = @p0，参数即主键值。
                Assert.Single(rendered.Parameters);
                Assert.Equal(7, rendered.Parameters[0].Value);
                Assert.Contains("DELETE", rendered.Sql);
                Assert.Contains("WHERE", rendered.Sql);
            }
        }
    }
}
