using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>空串门禁必须在参数绑定层生效</b>（B22 / B23，D312）。
    /// <para>
    /// <b>缺陷</b>：<c>EmptyStringWriteGuard</c> 自己的文档写着「<c>RequireValue</c> —— 参数绑定
    /// （<c>ParameterBinder</c>），覆盖 Insert / Update / Where / <b>Ado</b> 等全部单行路径」，
    /// 但全库 <c>EmptyStringWriteGuard.</c> 的调用点<b>只有 Builder 层</b>（Insert / Update / Upsert + 批量）。
    /// 于是两条真正出库的绑参路径 —— <c>CommandFactory</c> 与 <c>WaahDBLContext.AddRawParameter</c>
    /// —— 都只调 <c>ParameterBinder.Resolve</c>，<b>没有任何空串检查</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>Oracle 上 <c>db.Ado.ExecuteNonQuery(…, ParameterSpec.Input("p", ""))</c> 成功写入，读回来是 NULL；</item>
    /// <item><c>db.Ado.Proc("p").In("v", "")</c> 同理；</item>
    /// <item>同一份值走 <c>db.Insert(...)</c> 会抛 —— <b>同一个不变式，两个出口只修了一个</b>。</item>
    /// </list>
    /// <para>
    /// <b>修法</b>：把门禁挂到 <c>ParameterBinder.Resolve</c>（唯一绑参出口）。
    /// 这也顺带覆盖 <b>B23</b>：审计改写的是 <c>ParamNode.Value</c>，最终仍由
    /// <c>Resolve</c> 绑定 —— 所以「审计把值改成 <c>""</c>」现在也会被拦。
    /// </para>
    /// <para>
    /// <b>边界</b>：只管<b>参数值</b>。用户 SQL 文本里写死的字面量 <c>''</c> 属他自己的内容，库不管
    /// （那是 <c>Ado</c> 通道的本意：你自己写 SQL，你负责语义）。
    /// </para>
    /// </summary>
    public class EmptyStringBindingGuardTests
    {
        private const string Feature = "空字符串写入";

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            TestDialect dialect = new TestDialect();

            // 模拟 Oracle：没有「空字符串」这个概念。
            dialect.Capabilities.SupportsEmptyString = false;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b><c>Ado</c> 通道传空串参数 ⇒ 抛</b>（修前静默写 NULL）。
        /// <para>
        /// 这条是关键：它证明门禁<b>不在 Builder 层</b>也能挡住 —— 走的是
        /// <c>Ado → CreateCommand → CommandFactory → ParameterBinder.Resolve</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void Ado通道_空串参数_抛()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery(
                        "INSERT INTO t (name) VALUES (@p0)",
                        ParameterSpec.Input("p0", ""));
                });

                Assert.Equal(Feature, ex.Feature);

                // ★ 修前的行为是「把 SQL 发出去、库里存 NULL」—— 所以「一条 SQL 都没发」是判据的一部分。
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>存储过程 IN 参数传空串 ⇒ 抛</b>（走 <c>ProcBuilder → AddRawParameter → Resolve</c>）。
        /// </summary>
        [Fact]
        public void 存储过程IN参数_空串_抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 0;

            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.Proc("p_demo")
                        .In("v", "")
                        .Execute();
                });

                Assert.Equal(Feature, ex.Feature);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>查询里的空串常量不受影响</b>。
        /// <para>
        /// ★ 第一版修法的教训：门禁曾放在 <c>ParameterBinder.Resolve</c>（唯一绑参出口），
        /// 结果把 <c>Coalesce(x.Barcode, string.Empty)</c> 这类**合法查询写法**一起拦了 ——
        /// Oracle 真库的「拼接 + Coalesce」用例当场变红（实测 2 条）。
        /// 现在门禁在 <c>AddRawParameter</c>（Ado / Proc 出口），Builder 渲染的查询参数不经那里。
        /// </para>
        /// </summary>
        [Fact]
        public void 查询的空串常量_不拦()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                // 只渲染、不执行：证明 Builder 路径的 "" 常量不会被门禁拦。
                // ★ 不用 `Where(o => o.LotNo == "")` —— 那个撞的是**查询侧**已有的
                //   `EmptyStringComparisonGuard`（D187 的另一半），与本条无关。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { K = o.LotNo + Sql.Func.Coalesce(o.Status, "") })
                    .ToRendered().Sql;

                Assert.Contains("@p", sql);
            }
        }

        /// <summary>
        /// <b>多表 UPDATE 的 <c>Set</c> 常量值也要过门禁</b>（B24）。
        /// <para>
        /// 对照 <c>UpdateDeleteBuilders</c> 的单表版（那里有守卫）；表达式版走翻译器也有守卫，
        /// 只有「常量值」这一个是漏的。
        /// </para>
        /// <para>
        /// <b>当前不可达</b>（Oracle 的 <c>SupportsMultiTableUpdate = false</c>，构建期先被
        /// <c>DmlCapabilityGuard</c> 否决），所以这里用替身把两位都打开来验证 ——
        /// 一旦真有方言放开多表 UPDATE，这处就是立刻生效的静默错值。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表UPDATE常量Set_空串_抛()
        {
            TestDialect dialect = new TestDialect();
            dialect.Capabilities.SupportsEmptyString = false;
            dialect.Capabilities.SupportsMultiTableUpdate = true;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe, CustomerProbe>("o", "c")
                        .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                        .Update<OrderProbe>()
                        .Set(o => o.Status, "");
                });

                Assert.Equal(Feature, ex.Feature);
            }
        }

        /// <summary>
        /// <b>审计把值改写成 <c>""</c> ⇒ 抛</b>（B23 / D313）。
        /// <para>
        /// 修前：<c>AuditValueBinder</c> 只调长度守卫（B10 补的），空串改写绕过一切检查 ⇒
        /// Oracle 上静默落库 NULL，而不经审计直接写 <c>""</c> 会抛 —— 两个出口口径不一致。
        /// 修后：在审计漏斗（<c>Apply</c> / <c>TryApplyComputed</c>）里与长度守卫并排判。
        /// </para>
        /// </summary>
        [Fact]
        public void 审计改写为空串_抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    // 脱敏 / 打码规则里的典型写法：把原值改成空串。
                    if (e.Column.ColumnName == "lot_no")
                    {
                        e.NewValue = "";
                    }
                };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Values(new OrderProbe { LotNo = "x", Qty = 1m })
                        .Execute();
                });

                Assert.Equal(Feature, ex.Feature);
            }
        }

        /// <summary>
        /// <b>正常值不受影响</b>（防守卫过严）：非空串照常执行。
        /// </summary>
        [Fact]
        public void 非空串_放行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Ado.ExecuteNonQuery(
                    "INSERT INTO t (name) VALUES (@p0)",
                    ParameterSpec.Input("p0", "abc"));

                Assert.Single(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b><c>null</c> 不受影响</b>：null 本来就是「没有值」，门禁只管 <c>""</c>。
        /// </summary>
        [Fact]
        public void null值_放行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Ado.ExecuteNonQuery(
                    "INSERT INTO t (name) VALUES (@p0)",
                    ParameterSpec.Input("p0", null));

                Assert.Single(connection.SqlLog);
            }
        }
    }
}
