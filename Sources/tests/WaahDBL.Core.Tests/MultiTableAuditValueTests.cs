using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>多表 DML 的值审计</b>（D340）。
    /// <para>
    /// <b>缺口</b>：`MultiTableUpdateDeleteBuilders` 有 <c>EmptyStringWriteGuard</c> /
    /// <c>DmlRowScopeGuard</c> / <c>OutputCapabilityGuard</c> / <c>CrossTablePredicateGuard</c>，
    /// <b>唯独没有 <c>AuditValueBinder</c></b> —— 订阅了 <c>db.Aop.AuditValue</c> 的用户，
    /// 多表 UPDATE 的赋值<b>静默收不到</b>。与 B54（ReadOnly 只做单表）、
    /// B55（多表 CTE 门禁）是同一个形状：单表有、多表没有。
    /// </para>
    /// <para>
    /// <b>修复的一个设计约束</b>：多表的 SET 是<b>表达式</b>、没有实体行，
    /// 所以 <c>binder.Apply(column, entity: null, rowIndex: null, value)</c> ——
    /// 订阅者拿得到 <c>Kind</c> / <c>Table</c> / <c>Column</c> / <c>NewValue</c>，
    /// 拿不到 <c>Entity</c>（为 <c>null</c>）。
    /// </para>
    /// </summary>
    public class MultiTableAuditValueTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(false);
            options.Dialect.Capabilities.SupportsMultiTableUpdate = true;
            options.ConnectionFactory = delegate(string cs)
            {
                return new FakeConnection { NonQueryResult = 1 };
            };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>多表 UPDATE 的常量 SET 触发值审计</b>，且事件字段完整。
        /// <para>修前：一条事件都收不到（`AuditValueBinder` 从未被创建）。</para>
        /// </summary>
        [Fact]
        public void 多表Update的Set_触发值审计()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .Execute();

                Assert.Single(seen);

                AopAuditValueEventArgs args = seen[0];
                Assert.Equal(AopAuditKind.Update, args.Kind);
                Assert.Equal("status", args.Column.ColumnName);
                Assert.Equal("Refunded", args.NewValue);

                // ★ 多表 SET 没有实体行 —— 这是设计约束，不是缺陷。
                Assert.Null(args.Entity);

                // 表信息必须完整（订阅者靠它定位「改了哪张表」）。
                Assert.NotNull(args.Table);
                Assert.Equal("t_order", args.Table.TableName);
            }
        }

        /// <summary>
        /// <b>审计改写出来的值必须真正进入 SQL 参数</b> —— 这是值审计的核心用途
        /// （脱敏 / 打码 / 审计留痕后改值）。
        /// <para>
        /// 只断言「事件触发了」不够：如果改写值没被回写到参数，用户以为改了、
        /// 库里还是原值 —— 那是最坏的一种「看起来对」。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表Update的Set_审计改写值进入SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Column.ColumnName == "status")
                    {
                        e.NewValue = "masked";
                    }
                };

                RenderedSql rendered = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .ToRendered();

                // 参数里必须是审计后的值，不是原始的 "Refunded"。
                Assert.Contains("masked", ValuesOf(rendered));
                Assert.DoesNotContain("Refunded", ValuesOf(rendered));
            }
        }

        /// <summary>
        /// <b>对照：没有订阅者时不触发、值原样</b> —— 证明审计是零开销路径
        /// （`AuditValueBinder.Inactive`）。
        /// </summary>
        [Fact]
        public void 无订阅者_多表Set不审计_对照()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .ToRendered();

                Assert.Contains("Refunded", ValuesOf(rendered));
            }
        }

        private static string ValuesOf(RenderedSql rendered)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (object v in rendered.Parameters)
            {
                sb.Append(v).Append('|');
            }

            return sb.ToString();
        }
    }
}
