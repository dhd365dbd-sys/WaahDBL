using System;
using System.Linq;
using System.Reflection;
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
    /// 五项 DML 缺口的<b>现状钉住</b>（本组只验证、不改实现）。
    /// <para>
    /// 它记录的是「今天用这些写法会得到什么」——每条断言都对应一个具体缺口。
    /// 缺口补上之后这些用例应当<b>变红</b>，那正是提醒回来把它们翻成正向断言的信号；
    /// 所以每条注释都写清了预期将来的形态。
    /// </para>
    /// <para>
    /// 五项：① 冲突即跳过（DO NOTHING）② <c>FROM (VALUES …)</c> 常量表源
    /// ③ <c>SET col = DEFAULT</c> ④ 量化比较 <c>ALL/ANY/SOME</c> ⑤ <c>INSERT … DEFAULT VALUES</c>。
    /// 真库侧的语法事实见 <c>RealDb.Tests/29-GapProbe</c>。
    /// </para>
    /// </summary>
    public class DmlGapProbeTests
    {
        private static readonly IDialect[] AllDialects = new IDialect[]
        {
            new SqlServerDialect(),
            new MySqlDialect(),
            new PostgreSqlDialect(),
            new OracleDialect(),
            new SqliteDialect()
        };

        private static WaahDBLContext Ctx(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        // ═══════════════ ① 冲突即跳过（DO NOTHING）═══════════════

        /// <summary>
        /// <b>不调 <c>DoNothing()</c> 时仍是「冲突即全列覆盖」</b>：五方言一律渲染更新分支。
        /// <para>
        /// 这条是 <c>DoNothing()</c>（D136，已落地）的<b>对照组</b>：保证新能力是 opt-in 的、
        /// 没有把默认语义改掉。正向金样见 <c>34-UpsertRenderingTests</c> 的
        /// <c>*_Upsert_DoNothing_*</c> 五条。
        /// </para>
        /// </summary>
        [Fact]
        public void P1_默认upsert五方言都渲染更新分支_DoNothing是opt_in()
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                IDialect dialect = AllDialects[i];

                using (WaahDBLContext db = Ctx(dialect))
                {
                    string sql = db.Upsert<UpsertProbe>()
                        .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                        .ToRendered().Sql;

                    // 默认路径里不该出现任何「跳过」语法。
                    Assert.DoesNotContain("DO NOTHING", sql);
                    Assert.DoesNotContain("INSERT IGNORE", sql);

                    switch (dialect.Name)
                    {
                        case "SqlServer":
                        case "Oracle":
                            Assert.Contains("WHEN MATCHED THEN UPDATE SET", sql);
                            break;

                        case "MySql":
                            Assert.Contains("ON DUPLICATE KEY UPDATE", sql);
                            break;

                        default:
                            Assert.Contains("DO UPDATE SET", sql);
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// <b>「跳过无变化」仍然走 UPDATE 分支</b>：<c>.OnlyUpdateWhenChanged()</c> 只是加了
        /// 「新旧不等才写」的过滤条件，语句类型仍是 UPDATE ⇒ UPDATE 触发器照触发、序列照耗
        /// （PG 的 <c>DO UPDATE … WHERE false</c> 也不例外）。
        /// <para>
        /// 这正是它不能替代 <c>.DoNothing()</c> 的原因：用户要的是<b>不产生写入</b>，
        /// 不是<b>写了个没变的行</b>。两者的对照在真库侧有往返自证
        /// （<c>08-Upsert/02-DoNothingTests</c>）。
        /// </para>
        /// </summary>
        [Fact]
        public void P1_OnlyUpdateWhenChanged_仍是UPDATE分支_不是跳过()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                string sql = db.Upsert<UpsertProbe>()
                    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                    .OnlyUpdateWhenChanged()
                    .ToRendered().Sql;

                Assert.Contains("DO UPDATE SET", sql);
                Assert.Contains("IS DISTINCT FROM", sql);
            }
        }

        /// <summary>
        /// <b>空 <c>WhenMatched</c> 已改成构建期抛</b>（D136 顺带修）：修前五方言都会渲染出
        /// <c>… UPDATE SET </c> 后面什么都没有的非法 SQL，只能等执行时炸在数据库侧。
        /// <para>
        /// 文案必须指路 <c>.DoNothing()</c> —— 写空对象的真实意图几乎一定是「冲突时别动」。
        /// </para>
        /// </summary>
        [Fact]
        public void P1_空WhenMatched_构建期抛并指路DoNothing()
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                IDialect dialect = AllDialects[i];

                using (WaahDBLContext db = Ctx(dialect))
                {
                    InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                    {
                        db.Upsert<UpsertProbe>()
                            .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
                            .WhenMatched((e, i2) => new UpsertProbe { })
                            .ToRendered();
                    });

                    Assert.Contains("DoNothing", ex.Message);
                    Assert.Contains("空对象", ex.Message);
                }
            }
        }

        // ═══════════════ ③ UPDATE … SET col = DEFAULT ═══════════════

        /// <summary>
        /// <b>单参 <c>Set(o =&gt; o.Status)</c> 不是 SetDefault</b>：它是「批量按行对象取值」的列声明，
        /// 单独用于常规 UPDATE 会在执行期抛。
        /// <para>
        /// ★ D141 已补上真入口 <c>.SetDefault(o =&gt; o.Status)</c>（见 <c>44-DefaultValueTests</c>）。
        /// 本条继续钉住的是<b>既有陷阱</b>：单参重载不会变成 DEFAULT，别把两者搞混。
        /// </para>
        /// </summary>
        [Fact]
        public void P3_单参Set是批量列声明_不是SetDefault()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                string sql = db.Update<DmlOrderProbe>()
                    .Set(o => o.Status)
                    .Values(new DmlOrderProbe { Id = 1, Status = "x" })
                    .ToRendered().Sql;

                Assert.Contains("UPDATE", sql);
                Assert.Contains("= @p", sql);
            }
        }

        /// <summary>
        /// <c>Sql.Raw</c> 逃生舱<b>产不出可用的 DEFAULT</b>：它一律包一层括号，得到
        /// <c>SET "status" = (DEFAULT)</c> —— 真库实测只有 PostgreSQL 接受，SS / MySQL / Oracle / SQLite
        /// 全是语法错（见真库 <c>P3_SetDefault_裸DEFAULT四家支持_SQLite拒绝_括号形态仅PG接受</c>）。
        /// <para>
        /// 所以这一项<b>没有既有逃生舱</b>，必须新增 API + 方言能力位（SQLite 不支持裸 DEFAULT，
        /// 只能构建期否决并指路 <c>Sql.Raw</c> 写死的表达式或改由触发器/默认约束承担）。
        /// </para>
        /// </summary>
        [Fact]
        public void P3_Raw_DEFAULT_渲染成带括号形态_四家语法错()
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                IDialect dialect = AllDialects[i];

                using (WaahDBLContext db = Ctx(dialect))
                {
                    string sql = db.Update<DmlOrderProbe>()
                        .Set(o => o.Status, o => Sql.Raw<string>("DEFAULT"))
                        .Where(o => o.Id == 1)
                        .ToRendered().Sql;

                    Assert.Contains("= (DEFAULT)", sql);
                }
            }
        }

        // ═══════════════ ⑤ INSERT … DEFAULT VALUES ═══════════════

        /// <summary>
        /// <b>位置式 <c>Values(params object[])</c> 已从公开 API 删除</b>（D194），单实体 <c>Values(T)</c> 可用：
        /// <list type="bullet">
        /// <item><c>Values(1, "x")</c> / <c>.Values()</c> —— <b>编译不过</b>：没有位置式重载，也没有零参重载；</item>
        /// <item><c>Values(new T { … })</c> —— 正常渲染，列从属性读，顺序由 <c>Columns</c>/元数据决定；</item>
        /// <item><c>Columns(…).Values(new T { … })</c> —— 只渲染列清单里的列，其余列不进 SQL。</item>
        /// </list>
        /// <para>
        /// 这条用例用<b>反射</b>把「位置式重载不存在」钉死：反射看得见的 API 才是用户能调到的 API，
        /// 只靠「编译不过」没法在测试里断言。列数不匹配那一整类运行期错误也随之不可表达 —— 而
        /// <c>Insert</c> 恒把每一列都写成显式参数，<b>列的 DEFAULT 约束永远不会生效</b>，
        /// 「传全默认实体」并不等价于 <c>DEFAULT VALUES</c>（D141 的 <c>.DefaultValues()</c> 才是）。
        /// </para>
        /// </summary>
        [Fact]
        public void P5_位置式Values已删除_单实体写法可用()
        {
            // ① 反射：不存在「收 object[]（params）或零参」的 Values 重载。
            MethodInfo[] valuesOverloads = typeof(InsertBuilder<DmlOrderProbe>)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "Values")
                .ToArray();

            Assert.NotEmpty(valuesOverloads);
            for (int i = 0; i < valuesOverloads.Length; i++)
            {
                ParameterInfo[] ps = valuesOverloads[i].GetParameters();
                Assert.Single(ps);
                bool isUntypedArray = ps[0].ParameterType == typeof(object[])
                    || ps[0].GetCustomAttributes(typeof(ParamArrayAttribute), false).Length > 0;
                Assert.False(isUntypedArray,
                    "Values 不应再接受无类型的 object[]（params）—— 那正是列错位的来源。");
            }

            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                // ② 单实体：列从属性推断，值按列读。
                RenderedSql rendered = db.InsertInto<DmlOrderProbe>()
                    .Values(new DmlOrderProbe { Id = 1, Status = "Open" })
                    .ToRendered();
                Assert.Contains("(\"Id\", \"status\") VALUES (@p0, @p1)", rendered.Sql);
                Assert.Equal(1, rendered.Parameters[0].Value);
                Assert.Equal("Open", rendered.Parameters[1].Value);

                // ③ 显式 Columns 时只渲染清单内的列（其余属性不进 SQL）。
                string sql = db.InsertInto<DmlOrderProbe>()
                    .Columns(o => new { o.Status })
                    .Values(new DmlOrderProbe { Id = 99, Status = "Only" })
                    .ToRendered().Sql;
                Assert.Contains("(\"status\") VALUES (@p0)", sql);
                Assert.DoesNotContain("\"Id\"", sql);
            }
        }

        /// <summary>
        /// <b>实体插入恒写全列</b>：即使实体每个属性都是 CLR 默认值，SQL 里也是逐个显式参数，
        /// 不会退化成 <c>DEFAULT VALUES</c>，也不会省略列 —— DEFAULT 约束没有生效的机会。
        /// （要「真的走 DEFAULT」请用 D141 的 <c>.DefaultValues()</c>，那是<b>另一条</b>语句形态。）
        /// </summary>
        [Fact]
        public void P5_全默认实体仍逐列显式传值_约束不生效()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                string sql = db.InsertInto<DmlOrderProbe>()
                    .Values(new DmlOrderProbe[] { new DmlOrderProbe() })
                    .ToRendered().Sql;

                Assert.Contains("(\"Id\", \"status\") VALUES (@p0, @p1)", sql);
            }
        }

        // ═══════════════ ② FROM (VALUES …) 常量表源 ═══════════════

        /// <summary>
        /// <b>已知边界（D142 否决），不是待办</b>：<c>From&lt;T&gt;</c> 只接受「物理表」或
        /// 「<c>WithSubQuery</c> 绑定的派生表」。拿一个无 <c>[Table]</c> 的类型当表源，
        /// 构建期抛并指路 <c>WithSubQuery</c> —— 而 <c>WithSubQuery</c> 只能接另一个 ORM 查询的投影，
        /// <b>表达不了字面量行集</b>。
        /// <para>
        /// 这条断言是<b>刻意保留</b>的：D142 已判定不做 <c>FROM (VALUES …)</c> 常量表源
        /// （主场景由 L3 staging 覆盖、剩余场景窄、且五家实现参差），所以「没有 VALUES 源就构建期抛」
        /// 是<b>最终形态</b>，不是过渡形态 —— 不允许静默退化成别的语义。
        /// 将来若真重启该项，正确形态是统一渲染 <c>UNION ALL</c> 派生表（Oracle 每段补 <c>FROM dual</c>），
        /// 届时这条会自然变红，再按 D142 ④ 翻成正向断言。
        /// </para>
        /// </summary>
        [Fact]
        public void P2_无FromValues_投影类作表源构建期抛()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<ValuesRowProbe>("v").Select(v => v.Id).ToRendered();
                });

                // 报错指路是「补一个子查询」，不是「给常量行集」——正好说明缺的是表源种类。
                Assert.Contains("WithSubQuery", ex.Message);
            }
        }

        // ═══════════════ ④ 量化比较 ALL / ANY / SOME ═══════════════

        /// <summary>
        /// <c>Any()</c> 只能落成 <c>EXISTS</c>（这是「存在性」的正确翻译，不是缺陷）；
        /// 但<b>没有任何入口能产生 <c>&gt; ALL (…)</c> / <c>&gt; SOME (…)</c></b>——
        /// 量化比较的语义（与整集合逐元素比较）与 EXISTS 不同，写不出来。
        /// </summary>
        [Fact]
        public void P4_Any恒落EXISTS_无量化比较入口()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                string exists = db.From<DmlOrderProbe>()
                    .Where(o => db.From<DmlDetailProbe>((string)null).Where(x => x.OrderId == o.Id).Any())
                    .ToRendered().Sql;

                Assert.Contains("EXISTS (SELECT 1", exists);

                // 想写量化比较：半谓词形态被 Raw 的括号包死 ⇒ 语法错。
                string half = db.From<DmlDetailProbe>()
                    .Where(x => x.Qty > Sql.Raw<decimal>("ALL (SELECT qty FROM t_detail)"))
                    .ToRendered().Sql;

                Assert.Contains("> (ALL (SELECT", half);

                // 整谓词形态能过渲染，但列名/引号得按方言手写 —— 不可移植。
                string whole = db.From<DmlDetailProbe>()
                    .Where(x => Sql.Raw<bool>("qty > ALL (SELECT qty FROM t_detail WHERE order_id = 1)"))
                    .ToRendered().Sql;

                Assert.Contains("(qty > ALL (SELECT qty FROM t_detail WHERE order_id = 1))", whole);
            }
        }

        // ═══════════════ P4：量化比较 ALL / ANY / SOME —— 已决策「不提供」（D205）═══════════════
        //
        // 结论：**不新增 API、不新增能力位**。这不是「还没做」，是「有意不做」。
        //
        // 三条依据（都已真库实测）：
        // ① SQLite 连语法都没有（ALL / ANY / SOME 全被拒，`near "ALL": syntax error`）；
        // ② `ALL` 改写成 `NOT EXISTS` 对 NULL **不等价** —— 原生 `10 > ALL (…)` 在表里
        //    含一个 NULL 时是 UNKNOWN（0 行），而 `NOT EXISTS (… WHERE NOT (10 > nqty))`
        //    会把 NULL 行漏过去（3 行）。差 3 行不是报错，是静默多返回数据；
        //    见 `29-GapProbe/01-DmlGapSqlFacts.P4_ALL改写NOT_EXISTS对NULL不等价`。
        // ③ 空集语义反直觉：`x > ALL (空集)` 是 TRUE、`x > ANY (空集)` 是 FALSE，
        //    而这恰恰是 `x > (SELECT MAX(…))` 会算反的地方（TRUE vs UNKNOWN）。
        //
        // 替代路径（本库已有、且被多处用例覆盖）：
        //   `db.From<U>("u").Where(…).Any()`  → `EXISTS (SELECT 1 …)`
        //   `!db.From<U>("u").Where(…).Any()` → `NOT EXISTS (…)`
        // `ALL` 的手写形态必须显式表达 NULL 那一支：`WHERE v IS NULL OR NOT (x OP v)`。
        //
        // 本探针的作用因此从「记录缺口」转为「守卫决策」：用反射钉住能力位不存在，
        // 防止将来有人顺手补了一个「看起来更 SQL」的 API（那会绕过上面三条结论）。

        /// <summary>
        /// 量化比较（<c>ALL</c> / <c>ANY</c> / <c>SOME</c>）**已决策不提供 API**（D205）。
        /// <para>
        /// 断言的是「能力位不存在」这一事实 —— 它是决策的守卫，不是待办清单。
        /// 若这条变红，说明有人补了 <c>SupportsQuantifiedComparison</c>，
        /// 应先回答 D205 里的三个问题（SQLite 怎么办、NULL 不等价怎么办、空集语义怎么表达）。
        /// </para>
        /// </summary>
        [Fact]
        public void P4_量化比较_已决策不提供API_能力位不许出现()
        {
            Assert.Null(typeof(DialectCapabilities).GetProperty("SupportsQuantifiedComparison"));
        }
    }

    /// <summary>投影类占位（无 <c>[Table]</c>），用来探「能否直接作 VALUES 表源」。</summary>
    public class ValuesRowProbe
    {
        public int Id { get; set; }

        public decimal Qty { get; set; }
    }
}
