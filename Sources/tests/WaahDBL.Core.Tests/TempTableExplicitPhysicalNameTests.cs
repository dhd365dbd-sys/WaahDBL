using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>db.Table(表名)</c> 必须是「失效临时表名」的例外</b>（P42）。
    /// <para>
    /// <b>缺陷形态</b>：会话丢失后报错信息给的两条出路之一是"用 db.Table(表名) 明确指定实体表"。
    /// 但拦截按<b>SQL 文本</b>判（<c>SqlIdentifierMention.Appears</c>，引号只算边界），
    /// 而 <c>db.Table("hot")</c> 渲染出的 SQL 里同样含 <c>hot</c> ⇒ <b>同一个异常照旧</b>。
    /// 于是用户被<b>永久锁死</b>：同名业务表再也查不了，唯一出路是重建同名临时表（那又会再遮蔽业务表）。
    /// </para>
    /// <para>
    /// 改法：<c>db.Table(名)</c> 是<b>显式声明</b>"我要这个物理表"，这句话本身就否定了"我在用那张临时表"；
    /// 而那张临时表已经随会话消失。所以它的渲染产物带 <c>RenderedSql.ExplicitPhysicalNames</c>，
    /// 守卫遇到同名即放行。<b>裸 SQL 不放行</b>（无从得知它指的是哪张表）。
    /// </para>
    /// <para>
    /// 替身方言的 <c>MapTempTableName</c> 原样返回逻辑名 —— 与 PG / SQLite / MySQL 同形态，
    /// 也正是"名字撞车"能发生的那几家（SQL Server 有 <c>#</c> 前缀、Oracle 有 <c>TMP_前缀+随机后缀</c>，
    /// 它们的映射名与业务表名天然不撞）。
    /// </para>
    /// </summary>
    public class TempTableExplicitPhysicalNameTests
    {
        /// <summary>行类型映射到别的表；查"同名业务表"时用 <c>db.Table</c> 覆盖表名。</summary>
        [Table("t_phys_probe")]
        public class PhysProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private sealed class NamedClusterPolicy : RoutingPolicyBase<string>
        {
            protected override string ResolveGroup(string scope)
            {
                return scope;
            }
        }

        private sealed class Observed
        {
            internal readonly Dictionary<string, FakeConnection> ByConnectionString =
                new Dictionary<string, FakeConnection>(StringComparer.Ordinal);
        }

        private static WaahDBLContext CreateContext(Observed observed, out NamedClusterPolicy policy)
        {
            NamedClusterPolicy local = new NamedClusterPolicy();
            local.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            policy = local;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.RoutingPolicy = local;
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                observed.ByConnectionString[cs] = connection;
                return connection;
            };

            WaahDBLContext db = new WaahDBLContext(options);
            db.SetRoute("A");
            return db;
        }

        /// <summary>
        /// 建一张与业务表同名的临时表 → 会话丢失 → 名字进失效名单。
        /// </summary>
        private static TempTable<PhysProbe> LoseSession(WaahDBLContext db, Observed observed, string name)
        {
            TempTable<PhysProbe> tmp = db.TempTable<PhysProbe>(name).Create();

            observed.ByConnectionString["A-writer"].Kick();

            // 第一条提到该名字的语句把"名字在册、会话已死"推进成"失效"并拒绝
            Assert.Throws<InvalidOperationException>(
                delegate { db.Ado.ExecuteSql("SELECT * FROM " + name); });

            return tmp;
        }

        /// <summary>
        /// <b>查询：<c>db.Table(名)</c> 放行</b>，同名裸 SQL 仍然被拒。
        /// <para>旧实现：这一行就是 <c>InvalidOperationException</c> —— 报错推荐的出路走不通。</para>
        /// </summary>
        [Fact]
        public void 显式物理表位_越过失效名单()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                TempTable<PhysProbe> tmp = LoseSession(db, observed, "hot_phys");

                // ★ 显式声明"我要物理表 hot_phys" ⇒ 放行（旧实现在这里抛）
                List<PhysProbe> rows = db.From<PhysProbe>(db.Table("hot_phys")).ToList();

                Assert.Empty(rows);   // 替身返回空结果集：能执行到这一步即证明守卫放行了

                // ★ 裸 SQL 不放行：文本里只是"一个叫 hot_phys 的东西"，无从得知是哪张表
                Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteSql("SELECT * FROM hot_phys"); });

                // ★ 那张已失效的临时表本身也不放行 —— 那才是这一整套守护要拦的东西
                Assert.Throws<InvalidOperationException>(
                    delegate { TableSlot ignored = tmp.Slot; });
            }
        }

        /// <summary>
        /// <b>DML 目标同样放行</b>：显式物理表名不该只在 SELECT 链上生效
        /// （"同一动作两个出口"是本项目反复出过的错）。
        /// </summary>
        [Fact]
        public void 显式物理表位_DML目标也放行()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                LoseSession(db, observed, "hot_phys");

                db.From<PhysProbe>(db.Table("hot_phys")).ToList();   // 让会话自愈一次，拿到可用连接

                int updated = db.Update<PhysProbe>(db.Table("hot_phys"))
                    .Set(x => x.Name, "n")
                    .Where(x => x.Id == 1)
                    .Execute();

                Assert.Equal(0, updated);

                db.InsertInto<PhysProbe>(db.Table("hot_phys"))
                    .Values(new PhysProbe { Id = 2, Name = "x" })
                    .Execute();

                int deleted = db.Delete<PhysProbe>(db.Table("hot_phys"))
                    .Where(x => x.Id == 2)
                    .Execute();

                Assert.Equal(0, deleted);
            }
        }
    }
}
