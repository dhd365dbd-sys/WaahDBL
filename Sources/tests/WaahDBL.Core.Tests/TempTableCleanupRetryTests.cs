using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>临时表清理失败后必须留在重试队列里</b>（P43）。
    /// <para>
    /// <b>缺陷形态</b>：<c>CleanupTempTables</c> 无论成败都把表摘出兜底名单
    /// （注释原话：「失败也移除，避免下次重复尝试同一个坏对象」）。于是一次<b>连接瞬断</b>
    /// 造成的 DROP 失败就被当成永久失败 —— 下一次事务结束、Context 释放都不会再试。
    /// 其余四家的临时表随会话消失，漏一次无所谓；<b>Oracle 的 GTT 是 schema 里的持久对象</b>，
    /// 漏一次就是库里一个永久 <c>TMP_</c> 垃圾表，长期运行的 MES 会持续累积。
    /// </para>
    /// <para>
    /// <b>还有第二半</b>：清理失败后名字仍留在 <see cref="TempTableTracker"/> 的「本进程活着」名册里，
    /// 而 <c>DropOrphanTempTables</c> 正是靠那份名册跳过「自己人」—— 名册赖着不走，
    /// 启动期的唯一回收手段就永远失效。
    /// </para>
    /// </summary>
    public class TempTableCleanupRetryTests
    {
        [Table("t_retry_probe")]
        public class RetryProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static int CountDrop(FakeConnection connection)
        {
            int count = 0;
            for (int i = 0; i < connection.SqlLog.Count; i++)
            {
                if (connection.SqlLog[i] != null
                    && connection.SqlLog[i].StartsWith("DROP", StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// 事务结束时清理失败 ⇒ <b>不摘出名单</b>；Context 释放时再试一次并成功。
        /// </summary>
        [Fact]
        public void 事务结束清理失败_释放时会重试并成功()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<RetryProbe> table = db.TempTable<RetryProbe>("retry").Create();

                // 让「下一次发命令」直接失败，模拟连接瞬断。
                connection.ExecuteThrows = new InvalidOperationException("模拟连接瞬断");

                db.BeginTransaction();
                table.Drop();        // 事务内 ⇒ 推迟到事务结束
                db.Rollback();       // ⇒ CleanupTempTables(onlyDeferred: true) —— 这次 DROP 失败

                Assert.True(
                    TempTableTracker.IsAlive(((ITempTableCleanup)table).MappedName),
                    "清理失败后名字就被从名册里摘掉了：这张 GTT 以后既不会被重试，也扫不到。");

                // 连接恢复，释放 Context ⇒ 兜底清理应当**再试一次**。
                connection.ExecuteThrows = null;
            }

            // 两次 DROP：第一次失败（失败也留痕），第二次成功。
            Assert.Equal(2, CountDrop(connection));
        }

        /// <summary>
        /// 释放时仍然清理失败 ⇒ 名字必须从「本进程活着」名册里摘掉，否则启动期残留清理永远跳过它。
        /// </summary>
        [Fact]
        public void 释放时清理失败_名字必须从存活名册摘掉()
        {
            FakeConnection connection = new FakeConnection();
            string mappedName;

            using (WaahDBLContext db = CreateContext(connection))
            {
                TempTable<RetryProbe> table = db.TempTable<RetryProbe>("orphan").Create();
                mappedName = ((ITempTableCleanup)table).MappedName;

                Assert.True(TempTableTracker.IsAlive(mappedName), "建表成功后名字应当在名册里。");

                // 一直到 Context 释放都失败（模拟"连接在 Context 生命周期末尾已经断了"）。
                connection.ExecuteThrows = new InvalidOperationException("模拟连接已断");
            }

            Assert.False(
                TempTableTracker.IsAlive(mappedName),
                "Context 已经销毁，名字却还留在「本进程活着」名册里 —— "
                + "DropOrphanTempTables 会一直跳过它，Oracle 上的 TMP_ 垃圾表永远清不掉。");
        }

        // ───────────── 「DROP 失败」不等于「表还在」（P44）─────────────

        /// <summary>集群名 = 路由上下文（<c>SetRoute("A")</c> → 集群 A 的写主）。</summary>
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

        private static WaahDBLContext CreateRoutedContext(Observed observed, TempTableTestDialect dialect)
        {
            NamedClusterPolicy policy = new NamedClusterPolicy();
            policy.Define(new WriteCluster("A", "A-writer", new NamedConnection("A-r1", "A-r1-cs")));
            policy.Define(new WriteCluster("B", "B-writer", new NamedConnection("B-r1", "B-r1-cs")));

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.RoutingPolicy = policy;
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
        /// <b>DROP 失败但表已不在 ⇒ 必须当作"删掉了"</b>（P44）。
        /// <para>
        /// <b>缺陷形态</b>：P43 把清理改成「成功才摘名单」。但"DROP 报错"不等于"表还在" ——
        /// 连接瞬断时命令可能已在服务端执行完、只有响应丢了。此时若仍按失败处理：
        /// 名字留在 <c>_tempTableNames</c> ⇒ <c>ReleaseTempTableSessionIfIdle</c>（要求对象表与名字表都空）
        /// 永远不触发 ⇒ <b>会话钉子永远拆不掉</b> ⇒ 下一个 <c>BeginTransaction()</c> 还开在旧连接上
        /// ⇒ 事务内普通业务 DML 写进旧库/旧租户。
        /// </para>
        /// <para>
        /// 判据：清理之后再确认一次存在性（方言的 <c>TempTableExists</c>）。确证不在 ⇒ 视为已删；
        /// 查询本身失败 ⇒ 按"还在"处理（保守那侧才是安全的：把"还在"误判成"没了"会让语句落到
        /// 另一个库的同名业务表上）。
        /// </para>
        /// </summary>
        [Fact]
        public void DROP失败但表已不在_名字要摘掉_会话钉子要拆掉()
        {
            Observed observed = new Observed();
            TempTableTestDialect dialect = new TempTableTestDialect();

            using (WaahDBLContext db = CreateRoutedContext(observed, dialect))
            {
                TempTable<RetryProbe> table = db.TempTable<RetryProbe>("gone").Create();
                string mappedName = ((ITempTableCleanup)table).MappedName;

                FakeConnection sessionA = observed.ByConnectionString["A-writer"];

                // DROP 失败（模拟连接瞬断）+ 表其实已经不在
                sessionA.ExecuteThrows = new InvalidOperationException("模拟连接瞬断");
                dialect.ExistsResult = false;

                db.BeginTransaction();
                table.Drop();       // 事务内 ⇒ 推迟
                db.Rollback();      // ⇒ 清理：DROP 抛，但探测说"不在了"

                Assert.False(
                    TempTableTracker.IsAlive(mappedName),
                    "表已经不在，名字却还留在「本进程活着」名册里。");

                sessionA.ExecuteThrows = null;

                // ★ 钉子拆掉了 ⇒ 切到 B 后开的事务必须落在 B，而不是旧连接 A。
                db.SetRoute("B");
                using (Execution.WaahDBLTransaction tx = db.BeginTransaction())
                {
                    // ★ 事务开在哪条连接上，只能**在事务还活着时**看（Commit/Rollback 会把
                    //   FakeConnection.ActiveTransaction 清成 null）。
                    //   钉子还在 ⇒ 事务开在旧连接 A；钉子拆了 ⇒ 开在 B。
                    Assert.NotNull(observed.ByConnectionString["B-writer"].ActiveTransaction);
                    Assert.Null(observed.ByConnectionString["A-writer"].ActiveTransaction);

                    tx.Rollback();
                }
            }
        }

        /// <summary>
        /// <b>探测本身失败（连不上）⇒ 按"还在"处理</b>：名字必须留着（保守那侧才安全）。
        /// </summary>
        [Fact]
        public void 探测也无法确认_保持登记并留待重试()
        {
            FakeConnection connection = new FakeConnection();
            TempTableTestDialect dialect = new TempTableTestDialect();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                TempTable<RetryProbe> table = db.TempTable<RetryProbe>("unknown").Create();
                string mappedName = ((ITempTableCleanup)table).MappedName;

                // DROP 失败，而探测也拿不到答案（连接已断）—— 让探测抛。
                connection.ExecuteThrows = new InvalidOperationException("模拟连接已断");
                dialect.ExistenceProbeThrows = true;

                db.BeginTransaction();
                table.Drop();
                db.Rollback();

                Assert.True(
                    TempTableTracker.IsAlive(mappedName),
                    "连「表还在不在」都不知道，却把它当已删：后续提到它的语句会被路由到别的库。");
            }
        }

        /// <summary>
        /// <b>复核：事务内不能建临时表</b>（P44）。
        /// <para>
        /// 这条不是"顺手加的"——它在反向证明一件事：「deferred DROP 失败是因为建表随事务回滚」这条路
        /// <b>根本打不通</b>。建表就必须在事务外（五家 CREATE 的事务语义不一致：Oracle 隐式提交、
        /// PG/SS/SQLite 会被回滚、MySQL 不可回滚），所以"表不存在 ⇒ DROP 报错"的时序不存在；
        /// 而且五家的 DROP 都是 <b>IF EXISTS 形态</b>（SS 查 OBJECT_ID、Oracle 查 user_tables）。
        /// 真正需要防的是另一种：<b>DROP 报错但表其实已经不在</b>（连接瞬断，命令在服务端执行完、
        /// 响应丢了）—— 那条由上面「确证已不在 ⇒ 视为已删」覆盖。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务内建临时表_被拒绝()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (Execution.WaahDBLTransaction tx = db.BeginTransaction())
                {
                    InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                        delegate { db.TempTable<RetryProbe>("hot").Create(); });

                    Assert.Contains("不能在有活动事务时创建临时表", ex.Message);

                    tx.Rollback();
                }
            }
        }
    }
}
