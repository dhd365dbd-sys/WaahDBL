using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量 DML 的 staging 表必须与最终语句落在同一条连接上</b>（P42）。
    /// <para>
    /// <b>缺陷形态</b>：<c>DmlBulkExecutor</c> 四步（建 staging / 灌数 / 落目标 / 删 staging）里，
    /// 只有第三步的 SQL 文本含临时表名，因而只有它被路由到「持有临时表的那条会话」；
    /// 前三步按 <b>当前 route</b> 取连接。Oracle 的 L3 又<b>不自开事务</b>
    /// （<c>CREATE GLOBAL TEMPORARY TABLE</c> 是 DDL，开了也会被隐式提交，所以干脆不开）——
    /// 于是 staging 建在 B 的连接、最终 UPDATE 走 A 的会话 ⇒ <c>ORA-00942</c>。
    /// 其余四家只是<b>侥幸</b>正确：它们自开事务，而事务连接被钉在临时表会话上 ——
    /// 这正是"同一不变式两种写法"的典型。
    /// </para>
    /// <para>
    /// 改法：目标是临时表 ⇒ 四步<b>全部</b>显式要求会话连接
    /// （<c>GetOpenConnection(requireTempSession)</c> + <c>CreateCommand(…, requirePrimary: true)</c>）。
    /// </para>
    /// </summary>
    public class DmlBulkStagingConnectionTests
    {
        [Table("t_stg_probe")]
        public class StgProbe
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
            local.Define(new WriteCluster("B", "B-writer", new NamedConnection("B-r1", "B-r1-cs")));
            policy = local;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new L3TestBulkDialect();
            options.RoutingPolicy = local;
            options.ConnectionFactory = delegate(string cs)
            {
                FakeConnection connection = new FakeConnection();
                connection.NonQueryResult = 3;
                observed.ByConnectionString[cs] = connection;
                return connection;
            };

            return new WaahDBLContext(options);
        }

        /// <summary>这条语句是不是<b>staging 表</b>的语句（按 staging 名判，避免撞上普通 DDL）。</summary>
        private static bool IsStaging(string sql, string keyword)
        {
            return sql != null
                && sql.StartsWith(keyword, StringComparison.Ordinal)
                && sql.IndexOf("#stg", StringComparison.Ordinal) >= 0;
        }

        private static List<StgProbe> Rows(int count)
        {
            List<StgProbe> rows = new List<StgProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new StgProbe { Id = i + 1, Name = "n" + i });
            }

            return rows;
        }

        /// <summary>
        /// <b>建 staging 与落目标同连接</b>：目标表在 A 的会话，切到 B 之后跑 L3 批量更新 ——
        /// staging 的 CREATE / DROP 与最终 UPDATE 都必须出现在 <b>A</b> 的那条连接上。
        /// <para>旧实现：CREATE / DROP 出现在 B（当前 route），最终 UPDATE 在 A ⇒ Oracle 上 ORA-00942。</para>
        /// </summary>
        [Fact]
        public void 批量更新的staging与落目标同连接()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                db.SetRoute("A");

                using (TempTable<StgProbe> tmp = db.TempTable<StgProbe>("stg_target").Create())
                {
                    db.SetRoute("B");

                    int n = db.Update<StgProbe>(tmp)
                        .Set(x => x.Name)
                        .BulkThreshold(1)
                        .Values(Rows(3))
                        .Execute();

                    Assert.Equal(3, n);

                    FakeConnection sessionA = observed.ByConnectionString["A-writer"];

                    // ★ 判据必须带 staging 表名："CREATE" / "DROP" 单独判会撞上
                    //   `db.TempTable<T>().Create()` 自己那条 CREATE TEMP TABLE（它在 A 上是正常的）。
                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "CREATE"); });
                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "UPDATE"); });
                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "DROP"); });

                    // ★ B（当前 route）那条连接**一条 staging 语句都不该有** —— 修好之后它甚至不会被创建。
                    FakeConnection routeB;
                    if (observed.ByConnectionString.TryGetValue("B-writer", out routeB))
                    {
                        Assert.DoesNotContain(routeB.SqlLog, delegate(string sql) { return IsStaging(sql, "CREATE"); });
                        Assert.DoesNotContain(routeB.SqlLog, delegate(string sql) { return IsStaging(sql, "UPDATE"); });
                    }
                }
            }
        }

        /// <summary>同上，DELETE 通道（四步结构相同，但代码是另一份 —— 分开钉）。</summary>
        [Fact]
        public void 批量删除的staging与落目标同连接()
        {
            Observed observed = new Observed();
            NamedClusterPolicy policy;

            using (WaahDBLContext db = CreateContext(observed, out policy))
            {
                db.SetRoute("A");

                using (TempTable<StgProbe> tmp = db.TempTable<StgProbe>("stg_target").Create())
                {
                    db.SetRoute("B");

                    db.Delete<StgProbe>(tmp)
                        .BulkThreshold(1)
                        .Values(Rows(3))
                        .Execute();

                    FakeConnection sessionA = observed.ByConnectionString["A-writer"];

                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "CREATE"); });
                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "DELETE"); });
                    Assert.Contains(sessionA.SqlLog, delegate(string sql) { return IsStaging(sql, "DROP"); });
                }
            }
        }
    }
}
