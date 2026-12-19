using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>P21 闸门</b>：多表 UPDATE / DELETE 的方言能力门禁（V32 §8 三态守卫第 8 条）。
    /// <para>
    /// 判据只有一个 —— <c>SupportsMultiTableUpdate</c> / <c>SupportsMultiTableDelete</c>：
    /// 表池多于一张表时，这两个位决定方言能不能接。两个位此前在生产代码里<b>零消费</b> ——
    /// 唯一的否决发生在渲染器（<c>OracleRenderer.RenderMultiTableUpdate/Delete</c>、
    /// <c>SqliteRenderer.RenderMultiTableDelete</c>），而那两处 XML 注释都写着
    /// 「构建期已据能力标志先拒一次」——<b>那句注释描述的设计从未存在</b>。
    /// 本批把它接到 <c>DmlCapabilityGuard.EnsureMultiTableDmlSupported</c>，
    /// 并在 <c>MultiTableQueryBuilder</c> 的转向入口（<c>Update&lt;T&gt;()</c> /
    /// <c>Delete&lt;T&gt;()</c>）于<b>构建期</b>调用。
    /// </para>
    /// <para>
    /// <b>本文件只依赖 Core 的测试替身</b>（<see cref="TestDialect"/>），
    /// 不引用任何 provider —— 五家能力位的逐家金样在
    /// <c>Dialect.Tests/CrossDialect/07-MultiTableDmlRenderingTests.cs</c>。
    /// </para>
    /// </summary>
    public class MultiTableDmlCapabilityGuardTests
    {
        private static WaahDBLContext CreateContext(bool supportsMultiTableDml)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(supportsMultiTableDml);
            return new WaahDBLContext(options);
        }

        // ─────────────────── 一、抛点在构建期（不渲染也抛）───────────────────

        /// <summary>
        /// <b>本批核心断言</b>：能力位为 false 时，在<b>只构造链、不调 <c>ToRendered()</c></b>
        /// 的那一刻就抛。用例里<b>没有一次 <c>ToRendered()</c></b> ——
        /// 若门禁停在渲染期，这里会「不抛」而失败。
        /// </summary>
        [Fact]
        public void 构建期否决_多表Update_不渲染也抛()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Update<OrderProbe>();
                });

                Assert.Contains("SupportsMultiTableUpdate", ex.Message);
            }
        }

        /// <summary>DELETE 同理，两个入口必须同判、各查自己的位。</summary>
        [Fact]
        public void 构建期否决_多表Delete_不渲染也抛()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Delete<OrderProbe>();
                });

                Assert.Contains("SupportsMultiTableDelete", ex.Message);
            }
        }

        /// <summary>
        /// 否决文案必须<b>点名能力位</b>、主句直接说清「不支持<b>联表</b> X」，
        /// 并给出<b>一条真出路</b>（把关联条件收进 WHERE、退回单表）——
        /// 证明判定来自能力表，而不是硬编码一句「这个方言不行」。
        /// <para>
        /// ★ <b>P67b 更名</b>：原用例名是「……与<b>两条出路</b>」。第二条出路
        /// （「改写为 CTE 作源表的多表 DML」）走的是<b>同一个能力位</b>、照样被本守卫拦下，
        /// 是<b>假出路</b>，已删 ⇒ 用例名随之去掉"两条"。
        /// 本用例同时用 <c>DoesNotContain</c> 钉住「假出路不得复活」。
        /// </para>
        /// </summary>
        [Fact]
        public void 否决文案_点名能力位_主句为联表_且只留一条真出路()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .Update<OrderProbe>();
                });

                Assert.Contains("SupportsMultiTableUpdate", ex.Message);
                // ★ P67b 主句（整句一起断 ⇒ 同时锁住「方言」前缀 + 方言名派生 + 措辞）。
                //   替身的 Name 是 "Test" ⇒ 方言名确实按 Dialect.Name 派生，没有写死。
                Assert.Contains("方言 Test 不支持联表 UPDATE", ex.Message);
                // 真出路仍需在场。
                Assert.Contains("单表", ex.Message);
                // ★ 假出路不得复活：CTE 作源表的多表 DML 受同一能力位约束，走不通。
                Assert.DoesNotContain("CTE 作源表", ex.Message);
            }
        }

        // ─────────────────── 二、放行：能力位为 true 时正常走通 ───────────────────

        /// <summary>
        /// 能力位为 true（替身默认形态）时两个入口都放行 —— 防止门禁写成「一律拒绝」。
        /// </summary>
        [Fact]
        public void 放行_能力位为true时多表DML正常构建()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // ★ 本用例只关心「能力位为 true 时放行」，与行范围无关 ⇒ 显式 AllowAllRows()
                //   把「会改/删全部行」这个意图写明（否则会被 DmlRowScopeGuard 拦在更前面，
                //   就测不到能力位这条门禁了）。
                string updateSql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                string deleteSql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", updateSql);
                Assert.Contains("DELETE", deleteSql);
            }
        }

        // ─────────────────── 三、边界：单表 DML 不受这两位约束 ───────────────────

        /// <summary>
        /// <b>边界（防过度门禁）</b>：<b>单表</b> UPDATE/DELETE 五家都支持，
        /// 能力位为 false 也<b>必须放行</b> —— 门禁只该拦「多于一张表」。
        /// 若哪天有人把判定写成「DML 一律查多表位」，本用例立刻红。
        /// </summary>
        [Fact]
        public void 边界_单表DML在能力位为false时仍放行()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                string updateSql = db.Update<OrderProbe>(db["t"])
                    .Set(o => o.Status, "x")
                    .AllowAllRows()
                    .ToRendered().Sql;

                string deleteSql = db.Delete<OrderProbe>(db["t"])
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", updateSql);
                Assert.Contains("DELETE", deleteSql);
            }
        }

        /// <summary>
        /// <b>防漂移</b>：门禁判定必须逐字等于能力位的<b>析取形态</b>——
        /// 两位独立（SQLite 就是 Update=true / Delete=false 的不对称形态），
        /// 所以 UPDATE 只查 Update 位、DELETE 只查 Delete 位，不可互换、不可合并成一位。
        /// 本用例把四种组合都走一遍。
        /// </summary>
        [Theory]
        [InlineData(true, true, false, false)]
        [InlineData(true, false, false, true)]
        [InlineData(false, true, true, false)]
        [InlineData(false, false, true, true)]
        public void 防漂移_两位独立判定不可互换(
            bool supportsUpdate, bool supportsDelete,
            bool updateThrown, bool deleteThrown)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(false);
            options.Dialect.Capabilities.SupportsMultiTableUpdate = supportsUpdate;
            options.Dialect.Capabilities.SupportsMultiTableDelete = supportsDelete;

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                Assert.Equal(updateThrown, Throws(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c").Update<OrderProbe>();
                }));

                Assert.Equal(deleteThrown, Throws(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c").Delete<OrderProbe>();
                }));
            }
        }

        // ─────────────────── 四、门禁不影响 SQL 形态 ───────────────────

        /// <summary>
        /// 门禁是纯否决，不参与渲染：放行后的 SQL 与 P21 之前逐字一致（回归保护）。
        /// </summary>
        [Fact]
        public void 放行后SQL形态不变()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"c\".\"name\" = @p1",
                    sql);
            }
        }

        // ─────────────────── 工具 ───────────────────

        /// <summary>跑一次动作，报告是否抛（只认 <c>NotSupportedException</c>）。</summary>
        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (System.NotSupportedException)
            {
                return true;
            }
        }
    }
}
