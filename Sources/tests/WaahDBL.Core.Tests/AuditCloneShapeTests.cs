using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>审计克隆不能给实体加新约束</b>（V90 追加扫描）。
    /// <para>
    /// <b>此前是什么样</b>：<c>DmlAuditProjection.CloneWithAudit</c> 用
    /// <c>Activator.CreateInstance(typeof(T))</c> 造克隆 —— 那要求实体有<b>无参构造</b>。
    /// 这产生一个行为反转：
    /// </para>
    /// <list type="bullet">
    /// <item>不订阅审计时，<c>Insert</c> 只按属性读值，<b>完全不需要</b>无参构造；</item>
    /// <item>一旦 <c>db.Aop.AuditValue += …</c>，批量通道就走克隆 ⇒ 抛
    /// <c>MissingMethodException: No parameterless constructor defined for type …</c>。</item>
    /// </list>
    /// <para>
    /// 报文完全没提审计，用户只会以为是「加了行 AOP 代码把插入改坏了」。
    /// 「加了观测就写不进去」不是可接受的取舍 —— 改为 <c>MemberwiseClone</c>
    /// （复制字段、不跑构造函数），对「只有带参构造 / init-only / record」都成立。
    /// </para>
    /// </summary>
    public class AuditCloneShapeTests
    {
        /// <summary>
        /// <b>只有带参构造的实体也能被克隆并审计</b>。
        /// <para>
        /// 修复前这条会抛 <c>MissingMethodException</c>（因为 <c>Activator.CreateInstance</c>
        /// 找不到无参构造）。断言三件事：克隆成功、审计值写进了克隆、<b>原实体未被改</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void 克隆_只有带参构造的实体_也能审计()
        {
            using (WaahDBLContext db = CreateContext())
            {
                int audited = 0;
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    audited++;

                    if (string.Equals(e.Column.ColumnName, "Name", StringComparison.OrdinalIgnoreCase))
                    {
                        e.NewValue = "AUDITED";
                    }
                };

                TableInfo table = EntityMapper.Map(typeof(NoDefaultCtorProbe));
                List<NoDefaultCtorProbe> rows = new List<NoDefaultCtorProbe>
                {
                    new NoDefaultCtorProbe("original")
                };

                IList<object> clones = DmlAuditProjection.CloneWithAudit(
                    db, AopAuditKind.Insert, table, null, new List<ColumnInfo>(table.Columns), rows);

                Assert.NotNull(clones);
                Assert.Single(clones);

                NoDefaultCtorProbe clone = (NoDefaultCtorProbe)clones[0];

                Assert.Equal("AUDITED", clone.Name);

                // D124：审计不回写调用方实体。
                Assert.Equal("original", rows[0].Name);

                // 每格恰好一次（Id + Name 两列）。
                Assert.Equal(2, audited);
            }
        }

        /// <summary>
        /// <b>无订阅者时返回 null</b>：调用方据此回落到裸实体，连克隆都不做。
        /// <para>
        /// 这条同时是「零开销」的证据 —— 没订阅审计的项目不该因为这条通道存在就付出克隆成本。
        /// </para>
        /// </summary>
        [Fact]
        public void 克隆_无订阅者时返回null()
        {
            using (WaahDBLContext db = CreateContext())
            {
                TableInfo table = EntityMapper.Map(typeof(NoDefaultCtorProbe));
                List<NoDefaultCtorProbe> rows = new List<NoDefaultCtorProbe>
                {
                    new NoDefaultCtorProbe("a")
                };

                IList<object> clones = DmlAuditProjection.CloneWithAudit(
                    db, AopAuditKind.Insert, table, null, new List<ColumnInfo>(table.Columns), rows);

                Assert.Null(clones);
            }
        }

        /// <summary>
        /// 浅拷贝必须<b>复制全部映射列</b>（不只是被审计的那几列）——
        /// staging 需要的列集合随通道变化（UPDATE 是 keys ∪ set），漏列会让通道拿到 null。
        /// </summary>
        [Fact]
        public void 克隆_未被审计的列也原样带过去()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (string.Equals(e.Column.ColumnName, "Name", StringComparison.OrdinalIgnoreCase))
                    {
                        e.NewValue = "AUDITED";
                    }
                };

                TableInfo table = EntityMapper.Map(typeof(NoDefaultCtorProbe));

                NoDefaultCtorProbe source = new NoDefaultCtorProbe("original");
                source.Id = 42;

                // 只审计 Name 一列，Id 不在审计清单里。
                List<ColumnInfo> onlyName = new List<ColumnInfo>();
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    if (string.Equals(table.Columns[i].ColumnName, "Name", StringComparison.OrdinalIgnoreCase))
                    {
                        onlyName.Add(table.Columns[i]);
                    }
                }

                IList<object> clones = DmlAuditProjection.CloneWithAudit(
                    db, AopAuditKind.Insert, table, null, onlyName,
                    new List<NoDefaultCtorProbe> { source });

                NoDefaultCtorProbe clone = (NoDefaultCtorProbe)clones[0];

                Assert.Equal(42, clone.Id);       // 未审计的列照样带过去
                Assert.Equal("AUDITED", clone.Name);
            }
        }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>只有带参构造</b>的实体：没有隐式无参构造 —— 正是此前克隆会炸的形状。
        /// <para>
        /// 不放在共享实体文件里：它只服务本组用例，混进去会让别的测试以为这类实体是常规写法。
        /// </para>
        /// </summary>
        [Table("t_no_default_ctor")]
        internal sealed class NoDefaultCtorProbe
        {
            public NoDefaultCtorProbe(string name)
            {
                Name = name;
            }

            [Column(Name = "Id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "Name", Length = 50)]
            public string Name { get; set; }
        }
    }
}
