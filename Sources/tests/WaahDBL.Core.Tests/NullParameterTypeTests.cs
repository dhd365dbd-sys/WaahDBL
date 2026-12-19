using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>「空值参数没有类型」的两条漏网路径</b>（P43）。
    /// <para>
    /// 空值的类型只能来自<b>声明</b>：没有运行时类型可看。PostgreSQL 对无类型参数直接
    /// <c>42P08 could not determine data type of parameter</c>，而其余四家大多能容忍（
    /// SQL Server 猜 <c>nvarchar</c>、Oracle 猜 <c>varchar2</c>）——
    /// 于是「只有 PG 炸、报错还指向参数编号」是最难查的一类。
    /// </para>
    /// <list type="number">
    /// <item><b>表达式树里求值出来的 null</b>（闭包变量 / 静态字段 / 外层实例字段）：
    /// <c>CaseWhen(...).Else(局部 null)</c> 这类位置<b>没有列提示</b>，
    /// 唯一剩下的类型线索是表达式自身的静态类型 <c>node.Type</c>。
    /// 漏传它 ⇒ 无类型参数出库。</item>
    /// <item><b>裸 SQL 的匿名参数</b>：<c>SqlQuery("… (@n IS NULL OR name = @n)", new { n = (string)null })</c>。
    /// 反射时明明拿到了 <c>PropertyType</c>，构造 <c>ParameterSpec</c> 时却丢了它。
    /// 同一语义的另一个入口（<c>Sql.Param&lt;string&gt;</c>）能跑通 —— 「两入口行为不一致」。</item>
    /// </list>
    /// </summary>
    public class NullParameterTypeTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 闭包变量求值成 null 时，参数仍带声明类型（来自表达式静态类型）。
        /// </summary>
        [Fact]
        public void 闭包null_在无列提示位置_仍保留声明类型()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                string fallback = null;   // 局部变量：求值时是 null，静态类型是 string

                RenderedSql rendered = db.From<OrderProbe>()
                    .Select(x => new
                    {
                        // ELSE 位置没有列元数据可借用 ⇒ 只有 node.Type 能提供类型
                        V = Sql.CaseWhen(x.Qty > 1m, x.Status).Else(fallback).End()
                    })
                    .ToRendered();

                // p0 = 1m（decimal），p1 = ELSE 的 null（string）
                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Equal(typeof(string), rendered.Parameters[1].ClrType);
            }
        }

        /// <summary>
        /// 裸 SQL 的匿名对象参数：值为 null 时也要带上反射拿到的属性类型，<b>一路走到驱动绑定钩子</b>。
        /// <para>
        /// 判据取在 <c>IParameterValueTypeDialect.TryApplyParameterNullType</c>：那是空值类型
        /// <b>唯一的下游消费者</b>（各 provider 在这里把 CLR 类型翻成专有类型；PG 就是靠它避免
        /// <c>42P08</c>）。只断言 <c>ResolveParameters</c> 拿得到类型是不够的 ——
        /// 类型可能在「解析 → ParameterSpec → 绑定」这条链上任何一处掉地上，
        /// 而它掉在哪一处，用户看到的都是 PG 那句「无法确定参数类型」。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸SQL匿名null参数_带声明类型出库()
        {
            Dictionary<string, Type> types;
            Dictionary<string, object> values = NativeSql.ResolveParameters(
                new { n = (string)null, m = 1 }, out types);

            Assert.Null(values["n"]);
            Assert.Equal(typeof(string), types["n"]);

            // 非空值同样带着（类型声明与值不冲突）。
            Assert.Equal(typeof(int), types["m"]);

            // ★ 端到端：构造命令时，绑定钩子必须收到 string。
            RecordingNullTypeDialect dialect = new RecordingNullTypeDialect();
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                using (DbCommand command = NativeSql.BuildCommand(
                    db,
                    "SELECT * FROM t WHERE (@n IS NULL OR name = @n)",
                    new { n = (string)null },
                    CommandType.Text))
                {
                    Assert.Single(command.Parameters);
                }
            }

            Assert.Equal(typeof(string), dialect.LastNullType);
        }

        /// <summary>记录「空值绑定钩子收到了什么声明类型」的方言替身。</summary>
        private sealed class RecordingNullTypeDialect : TestDialect, IParameterValueTypeDialect
        {
            public Type LastNullType;

            public bool TryApplyParameterValueType(DbParameter parameter, Type clrType)
            {
                return false;
            }

            public bool TryApplyParameterNullType(DbParameter parameter, Type clrType)
            {
                LastNullType = clrType;
                return false;
            }
        }

        /// <summary>
        /// 字典形态没有静态类型可拿 —— 明确不猜（不能把「未知」伪装成 <c>object</c>）。
        /// </summary>
        [Fact]
        public void 字典参数_不猜类型()
        {
            Dictionary<string, Type> types;
            Dictionary<string, object> values = NativeSql.ResolveParameters(
                new Dictionary<string, object> { { "n", null } }, out types);

            Assert.Single(values);
            Assert.False(types.ContainsKey("n"));
        }
    }
}
