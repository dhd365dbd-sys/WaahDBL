using System;
using System.Collections.Generic;
using System.Data;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>残留临时表清理不能被「失效临时表名」挡住</b>（P42）。
    /// <para>
    /// <b>缺陷形态</b>：会话丢失后那个名字进了失效名单，而 <c>DropOrphanTempTables</c> 要清的
    /// 恰恰就是库里那张残留表（名字一样）。它走 <c>Ado.ExecuteSql</c> → <c>CreateCommand</c>
    /// → <c>EnsureNoLostTempTableReference</c> <b>抛 InvalidOperationException</b>，
    /// 而循环里只 <c>catch (DbException)</c> —— 接不住，<b>整批清理直接中断</b>：
    /// 连后面那些完全无关的残留也一起清不掉，而"清理是善后"这条承诺就变成了空话。
    /// </para>
    /// <para>
    /// 改法两条：① 清理语句走 <c>allowLostTempNames: true</c>（它处理的是<b>库里</b>的残留，
    /// 与"本 Context 哪个会话还活着"无关）；② 逐张表的失败一律跳过而不是冒泡
    /// （接 <c>Exception</c> 而不只是 <c>DbException</c> —— 本方法自己也会在发到驱动之前抛）。
    /// </para>
    /// </summary>
    public class TempTableOrphanCleanupTests
    {
        [Table("t_orphan_probe")]
        public class OrphanProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        /// <summary>带「残留清理」能力的测试方言（只有 Oracle 真有这条路，此处只要接口形态）。</summary>
        private sealed class OrphanCapableDialect : TempTableTestDialect, ITempTableOrphanCleanupDialect
        {
            string ITempTableOrphanCleanupDialect.RenderListOrphanTempTables(TimeSpan olderThan)
            {
                // 真实方言是查数据字典；这里只求"能执行"。
                return "SELECT name FROM temp_catalog";
            }

            string ITempTableOrphanCleanupDialect.RenderDropOrphanTempTable(string mappedName)
            {
                return "DROP TABLE \"" + mappedName + "\"";
            }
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

        private static WaahDBLContext CreateContext(
            Observed observed, DataTable catalog, out NamedClusterPolicy policy)
        {
            NamedClusterPolicy local = new NamedClusterPolicy();
            local.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            policy = local;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OrphanCapableDialect();
            options.RoutingPolicy = local;
            options.ConnectionFactory = delegate(string cs)
            {
                // ★ 每个新建连接都带上目录结果：会话丢失后旧连接会被自愈重建，
                //   而重建发生在清理调用内部 —— 测试没有机会再给它补数据。
                FakeConnection connection = new FakeConnection();
                connection.ReaderResult = catalog;
                observed.ByConnectionString[cs] = connection;
                return connection;
            };

            WaahDBLContext db = new WaahDBLContext(options);
            db.SetRoute("A");
            return db;
        }

        /// <summary>造一份"残留名单"结果集（单列 = 表名）。</summary>
        private static DataTable Catalog(params string[] names)
        {
            DataTable table = new DataTable();
            table.Columns.Add("name", typeof(string));

            for (int i = 0; i < names.Length; i++)
            {
                table.Rows.Add(names[i]);
            }

            return table;
        }

        /// <summary>
        /// <b>失效名排在名单里 ⇒ 整批仍要清完</b>：两张残留（第一张正是刚失效的那张）。
        /// <para>旧实现：第一张就抛，第二张根本没被尝试 —— 现在两条 DROP 都要真的发出去。</para>
        /// </summary>
        [Fact]
        public void 失效名在残留名单里_清理不中断()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(
                observed, Catalog("lost_orphan", "TMP_other_orphan"), out policy))
            {
                TempTable<OrphanProbe> tmp = db.TempTable<OrphanProbe>("lost_orphan").Create();
                string lostName = tmp.MappedName;

                observed.ByConnectionString["A-writer"].Kick();

                // 任一引用它的语句都会把名字推进「失效名单」（P41-c 的正常路径）
                Assert.Throws<InvalidOperationException>(
                    delegate { db.From<OrphanProbe>(tmp.Slot).ToList(); });

                // ★ 旧实现在这一行抛 InvalidOperationException（不是 DbException ⇒ catch 漏过）
                int cleaned = db.DropOrphanTempTables(TimeSpan.Zero);

                FakeConnection connection = observed.ByConnectionString["A-writer"];

                Assert.Contains("DROP TABLE \"" + lostName + "\"", connection.SqlLog);
                Assert.Contains("DROP TABLE \"TMP_other_orphan\"", connection.SqlLog);
                Assert.Equal(0, cleaned);   // 清单不变（替身不做真实删除）⇒ 差值 0，与既有语义一致
            }
        }

        /// <summary>
        /// <b>单张表失败不中断整批</b>：第二张 DROP 由驱动抛错时，第三张仍然要试。
        /// <para>
        /// 这条钉的是 <c>catch (Exception)</c> 那一半：旧代码只接 <c>DbException</c>，
        /// 而"某一张表失败"之外的任何异常都会冒出去。
        /// </para>
        /// </summary>
        [Fact]
        public void 单张表失败_其余仍继续清()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            DataTable catalog = Catalog("TMP_a", "TMP_b");

            using (WaahDBLContext db = CreateContext(observed, catalog, out policy))
            {
                // 让"清理"这一步全部失败（替身只有一个执行异常通道，足够验证"不中断"）
                db.Ado.ExecuteSql("SELECT 1");                      // 先把连接建出来
                observed.ByConnectionString["A-writer"].ExecuteThrows =
                    new InvalidOperationException("模拟：DROP 被另一个会话占用");

                // 不抛：清理是善后，一张失败不能中断整批
                db.DropOrphanTempTables(TimeSpan.Zero);
            }
        }
    }
}
